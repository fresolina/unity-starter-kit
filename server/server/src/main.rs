//! The network demo's server: `lsk_server` around the demo's arena.

use lsk_net::world::{World, determinism_check};
use lsk_server::{OPTIONS_HELP, Options};
use std::process::ExitCode;

fn main() -> ExitCode {
    let usage = || {
        format!(
            "lsk-server: authoritative game server for the Acurati Starter Kit network demo\n\n\
             Options:\n{OPTIONS_HELP}\n\n  \
             --selftest <ticks>    Run the scripted determinism check and print its hash, then exit"
        )
    };
    let mut selftest = None;
    let options = Options::parse(std::env::args().skip(1), |name, value| {
        if name != "--selftest" {
            return Ok(false);
        }
        selftest = Some(
            value
                .parse()
                .map_err(|_| format!("{name}: '{value}' is not a number"))?,
        );
        Ok(true)
    });
    let options = match options {
        Ok(Some(options)) => options,
        Ok(None) => {
            println!("{}", usage());
            return ExitCode::SUCCESS;
        }
        Err(message) => {
            eprintln!("{message}\n\n{}", usage());
            return ExitCode::from(2);
        }
    };
    if let Some(ticks) = selftest {
        // The Unity client shows the same number when it runs the same simulation.
        println!("{:08x}", determinism_check(ticks));
        return ExitCode::SUCCESS;
    }
    match lsk_server::run(options, World::new()) {
        Ok(()) => ExitCode::SUCCESS,
        Err(message) => {
            eprintln!("{message}");
            ExitCode::FAILURE
        }
    }
}
