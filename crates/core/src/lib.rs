//! Platform-agnostic core logic for Vibe Usage for Windows.
//!
//! Everything here is unit-testable on any OS (paths are injectable). The
//! backend connects these pieces to the native host.

pub mod claude_code;
pub mod claude_nonessential;
pub mod config;
pub mod quota_product;
pub mod rate_limit;
pub mod runtime;
pub mod statusline_hook;
pub mod tray_text;
pub mod version;

pub use rate_limit::{
    EgressRegion, ProviderRateLimit, RateLimitEmptyReason, RateLimitLiveFailure, RateLimitMeter,
    RateLimitMeterPart, RateLimitProvider, RateLimitSignIn, RateLimitSource, RateLimitStatus,
    RateLimitWindow,
};
