pub mod args;
pub mod macros;
pub mod paths;

/// The command line, plus the options in LaunchOptions.txt next to the MelonLoader folder.
pub fn args() -> Vec<String> {
    lazy_static::lazy_static! {
        static ref ALL: Vec<String> = {
            let mut all: Vec<String> = std::env::args().collect();
            let file = paths::BASE_DIR.join(crate::utils::launch_options::FILE_NAME);
            if let Ok(text) = std::fs::read_to_string(file) {
                all.extend(crate::utils::launch_options::parse(&text));
            }
            all
        };
    }
    ALL.clone()
}
