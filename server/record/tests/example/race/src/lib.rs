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
    fn this_does_not_count() {}
}
