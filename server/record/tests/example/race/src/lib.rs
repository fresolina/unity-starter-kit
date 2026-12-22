//! Nothing builds this. It is an example of what counts of a library's code.

pub mod kart;
pub mod kart2;

#[cfg(test)]
use std::fmt;

pub fn laps() -> u32 {
    #[cfg(test)]
    mod not_at_the_start_of_a_line {}
    3
}

#[cfg(test)]
mod tests {
    #[test]
    fn this_does_not_count() {
        let text = "a text over several lines,
pub fn looks_like_code() {
as this one";
        /*
and so does this
        */
    }
}

// Nor does this, or the next one.

#[cfg(test)]
mod more_tests {}
