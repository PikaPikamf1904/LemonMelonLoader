use chrono::{DateTime, Utc};
use jni::{
    objects::{JObject, JObjectArray, JString, JValueGen},
    JNIEnv,
};
use ndk_sys::AAssetManager;
use std::{
    ffi::CString,
    fs,
    io::{Cursor, Read, Seek, Write},
    time::UNIX_EPOCH,
};

use crate::{errors::DynErr, log, melonenv::paths, utils::asset_state};

pub fn copy_melonloader_data(env: &mut JNIEnv, modTime: DateTime<Utc>) -> Result<bool, DynErr> {
    let base = format!("{}/", paths::BASE_DIR.clone().display());
    let internal = paths::get_internal_data_path()?;
    let state_file = internal.join(asset_state::STATE_FILE);
    let installation = get_apk_path(env)?;
    let recorded = asset_state::is_recorded(&state_file, &installation);
    if !recorded {
        log!("First launch of this installation; copying all loader files");
        asset_state::forget(&state_file)?;
    }

    let complete = unsafe {
        let loader = copy_asset_to_path("MelonLoader", &base, env, modTime, recorded);
        copy_asset_to_path("dotnet", internal.to_str().unwrap(), env, modTime, recorded) && loader
    };
    if complete && !recorded {
        asset_state::record(&state_file, &installation)?;
    }
    Ok(complete)
}

fn get_apk_path(env: &mut JNIEnv) -> Result<String, DynErr> {
    let unity_class = env.find_class("com/unity3d/player/UnityPlayer")?;
    let activity = env.get_static_field(&unity_class, "currentActivity", "Landroid/app/Activity;")?.l()?;
    let path: JString = env.call_method(&activity, "getPackageCodePath", "()Ljava/lang/String;", &[])?.l()?.into();
    let path = env.get_string(&path)?.into();
    Ok(path)
}

unsafe fn copy_asset_to_path(
    path: &str,
    destination: &str,
    env: &mut JNIEnv,
    modTime: DateTime<Utc>,
    recorded: bool,
) -> bool {
    let mut complete = true;
    let unity_class_name = "com/unity3d/player/UnityPlayer";
    let unity_class = &env
        .find_class(unity_class_name)
        .expect("Failed to find class com/unity3d/player/UnityPlayer");

    let current_activity_obj: JObject = env
        .get_static_field(unity_class, "currentActivity", "Landroid/app/Activity;")
        .expect("Failed to get static field currentActivity")
        .l()
        .unwrap();

    let asset_manager_obj = env
        .call_method(
            current_activity_obj,
            "getAssets",
            "()Landroid/content/res/AssetManager;",
            &[],
        )
        .unwrap()
        .l()
        .unwrap();

    let path_string = env.new_string(path).unwrap();
    let base_string = env.new_string(destination).unwrap();

    let assets_array: JObjectArray = env
        .call_method(
            &asset_manager_obj,
            "list",
            "(Ljava/lang/String;)[Ljava/lang/String;",
            &[JValueGen::from(&path_string)],
        )
        .unwrap()
        .l()
        .unwrap()
        .into();

    let assets_length = env.get_array_length(&assets_array).unwrap();
    let assets_size = assets_length as usize;

    if assets_size == 0 {
        complete = copy_file(path, destination, env, modTime, recorded);
    } else {
        let full_path = format!("{}/{}", destination, path);
        create_directory(&full_path);

        for i in 0..assets_size {
            let asset = env
                .get_object_array_element(&assets_array, i as i32)
                .unwrap();
            let jstr: JString = asset.into();
            let asset_str: String = env.get_string(&jstr).unwrap().into();
            let asset_path = format!("{}/{}", path, asset_str);
            env.delete_local_ref(jstr).unwrap();

            complete &= copy_asset_to_path(&asset_path, destination, env, modTime, recorded);
        }
    }

    env.delete_local_ref(path_string).unwrap();
    env.delete_local_ref(base_string).unwrap();
    complete
}

/// False if the file could not be read from the APK; whatever was there before stays, and the next launch tries again.
unsafe fn copy_file(filename: &str, base: &str, env: &mut JNIEnv, modTime: DateTime<Utc>, recorded: bool) -> bool {
    let full_path = format!("{}/{}", base, filename);
    let file_time = fs::metadata(&full_path)
        .and_then(|m| m.modified())
        .ok()
        .map(|t| t.duration_since(UNIX_EPOCH).map_or(0, |d| d.as_secs() as i64));
    if !asset_state::needs_copy(file_time, modTime.timestamp(), recorded) {
        return true;
    }

    let asset_manager = get_asset_manager(env);

    let filename_cstr = CString::new(filename).unwrap();
    let asset = ndk_sys::AAssetManager_open(
        asset_manager,
        filename_cstr.as_ptr(),
        ndk_sys::AASSET_MODE_UNKNOWN as i32,
    );
    if asset.is_null() {
        log!("[ERROR] {filename} cannot be opened in the APK");
        return false;
    }
    // Written under another name and renamed when complete: files newer than the patch date are never copied again, so
    // a copy cut short (the user closes the app during the long first launch) would leave a truncated file for good.
    crate::utils::startup_monitor::line(filename);
    let partial_path = format!("{full_path}.partial");
    let mut output_stream = fs::File::create(&partial_path).unwrap();

    const BUFFER_SIZE: usize = 256 * 1024;
    let mut buffer = vec![0u8; BUFFER_SIZE];

    let failed = loop {
        let bytes_read = ndk_sys::AAsset_read(
            asset,
            buffer.as_mut_ptr() as *mut std::ffi::c_void,
            BUFFER_SIZE as usize,
        );
        if bytes_read <= 0 {
            break bytes_read < 0;
        }

        output_stream
            .write_all(&buffer[0..bytes_read as usize])
            .unwrap();
    };

    ndk_sys::AAsset_close(asset);
    if failed {
        log!("[ERROR] {filename} cannot be read from the APK");
        drop(output_stream);
        let _ = fs::remove_file(&partial_path);
        return false;
    }

    output_stream.flush().unwrap();
    drop(output_stream);
    fs::rename(&partial_path, &full_path).unwrap();
    true
}

fn create_directory(path: &str) -> bool {
    if !fs::metadata(&path).is_ok() {
        if fs::create_dir(&path).is_err() {
            return false;
        }
    }

    true
}

fn get_asset_manager(env: &mut JNIEnv) -> *mut AAssetManager {
    let unity_class_name = "com/unity3d/player/UnityPlayer";
    let unity_class = &env
        .find_class(unity_class_name)
        .expect("Failed to find class com/unity3d/player/UnityPlayer");

    let current_activity_obj: JObject = env
        .get_static_field(unity_class, "currentActivity", "Landroid/app/Activity;")
        .expect("Failed to get static field currentActivity")
        .l()
        .unwrap();

    let asset_manager = env.call_method(
        current_activity_obj,
        "getAssets",
        "()Landroid/content/res/AssetManager;",
        &[],
    );
    unsafe {
        return ndk_sys::AAssetManager_fromJava(
            env.get_native_interface(),
            asset_manager.unwrap().l().unwrap().as_raw(),
        );
    }
}

pub fn get_apk_modification_date(env: &mut JNIEnv) -> Result<DateTime<Utc>, DynErr> {
    let unity_class_name = "com/unity3d/player/UnityPlayer";
    let unity_class = &env
        .find_class(unity_class_name)
        .expect("Failed to find class com/unity3d/player/UnityPlayer");

    let current_activity_obj: JObject = env
        .get_static_field(unity_class, "currentActivity", "Landroid/app/Activity;")
        .expect("Failed to get static field currentActivity")
        .l()?;

    let asset_manager_obj = env
        .call_method(
            current_activity_obj,
            "getAssets",
            "()Landroid/content/res/AssetManager;",
            &[],
        )?
        .l()?;

    let native_asset_manager = unsafe {
        ndk_sys::AAssetManager_fromJava(env.get_native_interface(), asset_manager_obj.as_raw())
    };

    let empty_string = env.new_string("").unwrap();

    let assets_array: JObjectArray = env
        .call_method(
            &asset_manager_obj,
            "list",
            "(Ljava/lang/String;)[Ljava/lang/String;",
            &[JValueGen::from(&empty_string)],
        )?
        .l()?
        .into();

    let assets_length = env.get_array_length(&assets_array)? as usize;

    for i in 0..assets_length {
        let asset_obj: JString = env
            .get_object_array_element(&assets_array, i as i32)?
            .into();
        let asset_str: String = env.get_string(&asset_obj)?.into();

        if asset_str == "lemon_patch_date.txt" {
            let filename_cstr = CString::new(asset_str).unwrap();
            let asset = unsafe {
                ndk_sys::AAssetManager_open(
                    native_asset_manager,
                    filename_cstr.as_ptr(),
                    ndk_sys::AASSET_MODE_BUFFER as i32,
                )
            };

            let mut output_stream = Cursor::new(Vec::new());

            const BUFFER_SIZE: usize = 1024;
            let mut buffer = [0u8; BUFFER_SIZE];

            loop {
                let bytes_read = unsafe {
                    ndk_sys::AAsset_read(
                        asset,
                        buffer.as_mut_ptr() as *mut std::ffi::c_void,
                        BUFFER_SIZE as usize,
                    )
                };
                if bytes_read <= 0 {
                    break;
                }

                let slice = &buffer[0..bytes_read as usize];
                output_stream.write_all(slice)?;
            }

            unsafe {
                ndk_sys::AAsset_close(asset);
            };

            output_stream.flush()?;

            let mut contents = String::new();
            output_stream.rewind()?;
            output_stream.read_to_string(&mut contents)?;
            let date = DateTime::parse_from_rfc3339(&contents)?;
            return Ok(date.with_timezone(&Utc));
        }

        env.delete_local_ref(asset_obj)?;
    }

    env.delete_local_ref(empty_string)?;

    Ok(DateTime::from_timestamp_nanos(i64::MAX))
}
