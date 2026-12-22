//! Launch options from a file. Android starts apps without a command line, so options could not be given there at all.
//! The managed side reads the same file (MelonLaunchOptions.cs). No dependencies, tested on the host.

pub const FILE_NAME: &str = "LaunchOptions.txt";

/// One option per line, a value after `=`; empty lines and lines that start with `#` are skipped.
pub fn parse(text: &str) -> Vec<String> {
    text.trim_start_matches('\u{feff}')
        .lines()
        .map(str::trim)
        .filter(|line| !line.is_empty() && !line.starts_with('#'))
        .map(String::from)
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn one_option_per_line() {
        let text = "\u{feff}--melonloader.debug\r\n\r\n# comment\n  --melonloader.maxlogs=5  \n";
        assert_eq!(parse(text), ["--melonloader.debug", "--melonloader.maxlogs=5"]);
        assert!(parse("").is_empty());
    }
}
