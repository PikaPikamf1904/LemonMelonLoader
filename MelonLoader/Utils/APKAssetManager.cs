using System;
using System.IO;
using System.Linq;
using JNISharp.NativeInterface;

namespace MelonLoader.Utils;

public static class APKAssetManager
{
    private static JObject assetManager;

    public static void Initialize()
    {
        GetAndroidAssetManager();
    }

    public static void CopyAdditionalData()
    {
        SaveItemToDirectory("copyToBase/", MelonEnvironment.MelonBaseDirectory, false);
    }

    public static void SaveItemToDirectory(string itemPath, string copyBase, bool includeInitial = true)
    {
        string[] contents = GetDirectoryContents(itemPath);
        if (contents.Length == 0)
        {
            string path = includeInitial ? itemPath : itemPath[(itemPath.IndexOf('/') + 1)..];
            if (string.IsNullOrEmpty(path))
                return;

            string outPath = Path.Combine(copyBase, path);
            string outDir = Path.GetDirectoryName(outPath);

            if (!Directory.Exists(outDir))
                Directory.CreateDirectory(outDir);

            using Stream assetStream = GetAssetStream(itemPath);
            if (assetStream == null)
                return; // for example an empty folder

            using FileStream fileStream = File.Open(outPath, FileMode.Create);
            CopyAll(assetStream, fileStream);
            return;
        }

        foreach (string item in contents)
        {
            SaveItemToDirectory(Path.Combine(itemPath, item), copyBase, includeInitial);
        }
    }

    public static byte[] GetAssetBytes(string path)
    {
        using Stream stream = GetAssetStream(path);
        return stream == null ? [] : ReadAll(stream);
    }

    internal static byte[] ReadAll(Stream stream)
    {
        using MemoryStream outputStream = new((int)stream.Length); // what Java calls available(): a good guess, not a promise
        CopyAll(stream, outputStream);
        return outputStream.Length == outputStream.Capacity ? outputStream.GetBuffer() : outputStream.ToArray();
    }

    private static void CopyAll(Stream from, Stream to) // Stream.CopyTo does not exist on .NET 3.5
    {
        byte[] buffer = new byte[APKAssetStream.ChunkSize];
        for (int read; (read = from.Read(buffer, 0, buffer.Length)) > 0;)
            to.Write(buffer, 0, read);
    }

    public static Stream GetAssetStream(string path)
    {
        using JString pathString = JNI.NewString(path);
        JObject asset = JNI.CallObjectMethod<JObject>(assetManager, JNI.GetMethodID(JNI.GetObjectClass(assetManager), "open", "(Ljava/lang/String;)Ljava/io/InputStream;"), new JValue(pathString));
        HandleException(); // a missing file: no further JNI call is allowed while the exception is pending
        if (asset == null || !asset.Valid())
            return null;

        return new APKAssetStream(asset);
    }

    public static string[] GetDirectoryContents(string directory)
    {
        JString pathString = JNI.NewString(directory);
        JObjectArray<JString> assets = JNI.CallObjectMethod<JObjectArray<JString>>(assetManager, JNI.GetMethodID(JNI.GetObjectClass(assetManager), "list", "(Ljava/lang/String;)[Ljava/lang/String;"), new JValue(pathString));

        string[] cleanAssets = assets.Select(a => a.GetString()).ToArray();
        HandleException();

        return cleanAssets;
    }

    public static bool DoesAssetExist(string path)
    {
        // using `list` isn't as fast as just calling open, but this allows the function to not crash on debuggable builds of apps
        string containingDir = path[..path.LastIndexOf('/')];
        JString pathString = JNI.NewString(containingDir);
        JObjectArray<JString> assets = JNI.CallObjectMethod<JObjectArray<JString>>(assetManager, JNI.GetMethodID(JNI.GetObjectClass(assetManager), "list", "(Ljava/lang/String;)[Ljava/lang/String;"), new JValue(pathString));

        bool exists = assets.Any(js =>
        {
            string asset = JNI.GetJStringString(js);
            return path.EndsWith(asset);
        });

        HandleException();

        return exists;
    }

    /// <summary>The app's own versionName (Unity's bundleVersion), or null.</summary>
    internal static string GetPackageVersionName()
    {
        try
        {
            using JObject activity = GetCurrentActivity();
            JClass activityClass = JNI.GetObjectClass(activity);
            using JString packageName = JNI.CallObjectMethod<JString>(activity, JNI.GetMethodID(activityClass, "getPackageName", "()Ljava/lang/String;"));
            using JObject manager = JNI.CallObjectMethod<JObject>(activity, JNI.GetMethodID(activityClass, "getPackageManager", "()Landroid/content/pm/PackageManager;"));
            using JObject info = JNI.CallObjectMethod<JObject>(manager,
                JNI.GetMethodID(JNI.GetObjectClass(manager), "getPackageInfo", "(Ljava/lang/String;I)Landroid/content/pm/PackageInfo;"),
                new JValue(packageName), new JValue(0));
            using JString version = JNI.GetObjectField<JString>(info, JNI.GetFieldID(JNI.GetObjectClass(info), "versionName", "Ljava/lang/String;"));
            return version != null && version.Valid() ? version.GetString() : null;
        }
        catch (Exception ex)
        {
            if (MelonDebug.IsEnabled())
                MelonLogger.Error(ex);
            return null;
        }
        finally
        {
            HandleException();
        }
    }

    private static JObject GetCurrentActivity()
    {
        JClass unityClass = JNI.FindClass("com/unity3d/player/UnityPlayer");
        JFieldID activityFieldId = JNI.GetStaticFieldID(unityClass, "currentActivity", "Landroid/app/Activity;");
        return JNI.GetStaticObjectField<JObject>(unityClass, activityFieldId);
    }

    private static void HandleException()
    {
        if (JNI.ExceptionCheck())
            JNI.ExceptionClear();
    }

    private static void GetAndroidAssetManager()
    {
        if (assetManager?.Valid() ?? false)
            return;

        JObject currentActivityObj = GetCurrentActivity();
        JObject assetManagerObj = JNI.CallObjectMethod<JObject>(currentActivityObj, JNI.GetMethodID(JNI.GetObjectClass(currentActivityObj), "getAssets", "()Landroid/content/res/AssetManager;"));

        HandleException();

        assetManager = assetManagerObj;
    }

    public class APKAssetStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        private JMethodID AVAILABLE_JMID;
        public override long Length
        {
            get
            {
                int length = JNI.CallMethod<int>(_streamObject, AVAILABLE_JMID);
                HandleException();
                return length;
            }
        }

        private JMethodID MARKSUPPORTED_JMID;
        private JMethodID SKIP_JMID;
        private JMethodID RESET_JMID;
        public override long Position
        {
            get => _pos;
            set
            {
                bool canMark = JNI.CallMethod<bool>(_streamObject, MARKSUPPORTED_JMID);
                if (!canMark)
                    throw new NotImplementedException();

                JNI.CallVoidMethod(_streamObject, RESET_JMID);
                if (value > 0)
                {
                    long val = JNI.CallMethod<long>(_streamObject, SKIP_JMID, new JValue(value));
                    _pos = val;
                }
                else
                    _pos = 0;

                HandleException();
            }
        }
        private long _pos = 0;

        internal const int ChunkSize = 256 * 1024;

        private JObject _streamObject;
        private JArray<sbyte> _javaBuffer;

        public APKAssetStream(JObject obj)
        {
            _streamObject = obj;
            AVAILABLE_JMID = JNI.GetMethodID(JNI.GetObjectClass(_streamObject), "available", "()I");
            READ_JMID = JNI.GetMethodID(JNI.GetObjectClass(_streamObject), "read", "([BII)I");
            MARKSUPPORTED_JMID = JNI.GetMethodID(JNI.GetObjectClass(_streamObject), "markSupported", "()Z");
            SKIP_JMID = JNI.GetMethodID(JNI.GetObjectClass(_streamObject), "skip", "(J)J");
            RESET_JMID = JNI.GetMethodID(JNI.GetObjectClass(_streamObject), "reset", "()V");
        }

        public override void Flush()
        {
        }

        private JMethodID READ_JMID;
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0)
                return 0;

            count = Math.Min(count, ChunkSize);
            if (_javaBuffer == null || _javaBuffer.Length < count)
            {
                _javaBuffer?.Dispose();
                _javaBuffer = JNI.NewArray<sbyte>(count);
            }

            int read = JNI.CallMethod<int>(_streamObject, READ_JMID, new JValue(_javaBuffer), new JValue(0), new JValue(count));
            if (JNI.ExceptionCheck())
            {
                JNI.ExceptionClear();
                throw new IOException("Reading from the APK failed."); // not the end of the file: the caller must not take what it has for all
            }
            if (read <= 0) // Java returns -1 at the end
                return 0;

            Buffer.BlockCopy(JNI.GetArrayRegion(_javaBuffer, 0, read), 0, buffer, offset, read);
            _pos += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotImplementedException();
        }

        public override void SetLength(long value)
        {
            throw new NotImplementedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotImplementedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (!disposing || _streamObject == null)
                return;

            JMethodID closeMethodID = JNI.GetMethodID(JNI.GetObjectClass(_streamObject), "close", "()V");
            JNI.CallVoidMethod(_streamObject, closeMethodID);
            HandleException();

            _javaBuffer?.Dispose();
            _streamObject.Dispose();
            _streamObject = null;
        }
    }
}
