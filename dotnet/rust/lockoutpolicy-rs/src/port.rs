//! The Rust port of `src/Pencil2.Application/Auth/LockoutPolicy.cs`.

#![forbid(unsafe_code)]

use serde_json::{Value, json};

const MAX_ATTEMPTS_BEFORE_LOCK: i64 = 5;
const LOCKOUT_SCHEDULE_MS: &[i64] = &[5_000, 15_000, 30_000, 60_000, 120_000];
const ATTEMPT_TTL_MS: i64 = 30 * 60_000;

struct AttemptRecord {
    attempts: i64,
    locked_until_ms: i64,
    updated_at_ms: i64,
}

fn parse_record(val: Option<&Value>) -> Option<AttemptRecord> {
    let obj = val?.as_object()?;
    if obj.get("$undefined").and_then(Value::as_bool) == Some(true) {
        return None;
    }
    Some(AttemptRecord {
        attempts: obj.get("Attempts").and_then(Value::as_i64).unwrap_or(0),
        locked_until_ms: obj
            .get("LockedUntilMs")
            .and_then(Value::as_i64)
            .unwrap_or(0),
        updated_at_ms: obj.get("UpdatedAtMs").and_then(Value::as_i64).unwrap_or(0),
    })
}

fn is_expired(rec: Option<&AttemptRecord>, now_ms: i64) -> bool {
    let Some(r) = rec else {
        return true;
    };
    if r.updated_at_ms <= 0 {
        return false;
    }
    if now_ms < r.updated_at_ms {
        return true;
    }
    now_ms - r.updated_at_ms > ATTEMPT_TTL_MS
}

/// Port of `IsAttemptRecordExpired` (`src/Pencil2.Application/Auth/LockoutPolicy.cs:17`).
pub fn is_attempt_record_expired(record: Option<Value>, now_ms: i64) -> Result<bool, String> {
    // INFALLIBLE: pure i64 timestamp comparison.
    let parsed = parse_record(record.as_ref());
    Ok(is_expired(parsed.as_ref(), now_ms))
}

/// Port of `NextLockoutDurationMs` (`src/Pencil2.Application/Auth/LockoutPolicy.cs:39`).
pub fn next_lockout_duration_ms(attempt_count: i64) -> Result<i64, String> {
    // INFALLIBLE: bounded schedule lookup.
    if attempt_count < MAX_ATTEMPTS_BEFORE_LOCK {
        return Ok(0);
    }
    let delta = attempt_count.saturating_sub(MAX_ATTEMPTS_BEFORE_LOCK);
    let max_tier = (LOCKOUT_SCHEDULE_MS.len() - 1) as i64;
    let tier = delta.min(max_tier) as usize;
    Ok(LOCKOUT_SCHEDULE_MS[tier])
}

/// Port of `EvaluateLoginAttempt` (`src/Pencil2.Application/Auth/LockoutPolicy.cs:50`).
pub fn evaluate_login_attempt(record: Option<Value>, now_ms: i64) -> Result<Value, String> {
    // INFALLIBLE: pure evaluation returning fixed JSON shape.
    let Some(rec) = parse_record(record.as_ref()) else {
        return Ok(json!({ "Allowed": true, "Expired": false, "RetryAfterMs": 0 }));
    };
    if is_expired(Some(&rec), now_ms) {
        return Ok(json!({ "Allowed": true, "Expired": true, "RetryAfterMs": 0 }));
    }
    if rec.locked_until_ms > now_ms {
        return Ok(json!({
            "Allowed": false,
            "Expired": false,
            "RetryAfterMs": rec.locked_until_ms.wrapping_sub(now_ms),
        }));
    }
    Ok(json!({ "Allowed": true, "Expired": false, "RetryAfterMs": 0 }))
}

/// Port of `BuildFailedAttemptUpdate` (`src/Pencil2.Application/Auth/LockoutPolicy.cs:70`).
pub fn build_failed_attempt_update(existing: Option<Value>, now_ms: i64) -> Result<Value, String> {
    // INFALLIBLE: pure state transition returning AttemptRecord JSON.
    let parsed = parse_record(existing.as_ref());
    let count = parsed.as_ref().map_or(0, |r| r.attempts).wrapping_add(1);
    let mut locked_until = parsed.as_ref().map_or(0, |r| r.locked_until_ms);
    if count >= MAX_ATTEMPTS_BEFORE_LOCK {
        locked_until = now_ms.wrapping_add(next_lockout_duration_ms(count)?);
    }
    Ok(json!({
        "Attempts": count,
        "LockedUntilMs": locked_until,
        "UpdatedAtMs": now_ms,
    }))
}
