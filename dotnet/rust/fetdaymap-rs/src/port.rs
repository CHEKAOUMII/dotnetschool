//! Port of the bridged `FetDayMap` helpers.
//!
//! `MapDays`, `SplitPeriodSuffix`, and `GetPeriod` stay in C#: their `DayOfWeek`
//! and `FetDayPeriod` values do not cross the bridge. An unrecognized mode is a
//! full day here; only the kept mappers throw `FET_UNSUPPORTED_MODE`.

#![forbid(unsafe_code)]

const PARSE: &str = "Pencil2.Infrastructure.ImportCenter.Readers.Fet.FetDocumentParseException";

fn arg_null(name: &str) -> String {
    format!("System.ArgumentNullException: Value cannot be null. (Parameter '{name}')")
}

fn hour_out_of_range(hour_index: i64) -> String {
    format!("{PARSE}: FET hour index {hour_index} is out of range.")
}

fn is_mornings_afternoons(mode: Option<&str>) -> bool {
    mode.is_some_and(|value| value.eq_ignore_ascii_case("Mornings_Afternoons"))
}

fn ascii_lower(unit: u16) -> u16 {
    if (b'A' as u16..=b'Z' as u16).contains(&unit) {
        unit + 32
    } else {
        unit
    }
}

fn ends_with_ignore_ascii(name: &str, suffix: &str) -> bool {
    let name: Vec<u16> = name.encode_utf16().collect();
    let suffix: Vec<u16> = suffix.encode_utf16().collect();
    if name.len() < suffix.len() {
        return false;
    }
    name[name.len() - suffix.len()..]
        .iter()
        .zip(suffix.iter())
        .all(|(left, right)| ascii_lower(*left) == ascii_lower(*right))
}

/// Port of `HasPeriodSuffix`.
pub fn has_period_suffix(day_name: Option<String>) -> Result<bool, String> {
    let Some(day_name) = day_name else {
        return Err(arg_null("dayName"));
    };
    Ok(ends_with_ignore_ascii(&day_name, "_m") || ends_with_ignore_ascii(&day_name, "_s"))
}

/// Port of `GetSlotKey`.
pub fn get_slot_key(mode: Option<String>, hour_index: i64) -> Result<String, String> {
    let limit: i64 = if is_mornings_afternoons(mode.as_deref()) {
        4
    } else {
        8
    };
    if !(1..=limit).contains(&hour_index) {
        return Err(hour_out_of_range(hour_index));
    }
    Ok(format!("H{hour_index}"))
}

/// Port of `LastHourOfHalfDay`.
pub fn last_hour_of_half_day(
    mode: Option<String>,
    hour_index: i64,
    hours_per_day: i64,
) -> Result<i64, String> {
    if is_mornings_afternoons(mode.as_deref()) {
        if hour_index < 1 || hour_index > hours_per_day {
            return Err(hour_out_of_range(hour_index));
        }
        return Ok(hours_per_day);
    }
    if !(1_i64..=8).contains(&hour_index) {
        return Err(hour_out_of_range(hour_index));
    }
    Ok(if hour_index <= 4 { 4 } else { 8 })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn suffixes_slots_and_half_day_bounds() {
        assert!(has_period_suffix(Some("الإثنين_m".to_string())).unwrap());
        assert!(has_period_suffix(Some("Lundi_S".to_string())).unwrap());
        assert!(!has_period_suffix(Some("السبت".to_string())).unwrap());
        assert!(has_period_suffix(None).is_err());
        assert_eq!(
            get_slot_key(Some("Mornings_Afternoons".to_string()), 4).unwrap(),
            "H4"
        );
        assert!(get_slot_key(Some("mornings_afternoons".to_string()), 5).is_err());
        assert_eq!(get_slot_key(Some("Normal".to_string()), 8).unwrap(), "H8");
        assert_eq!(get_slot_key(None, 3).unwrap(), "H3");
        assert_eq!(
            last_hour_of_half_day(Some("Mornings_Afternoons".to_string()), 1, 4).unwrap(),
            4
        );
        assert_eq!(
            last_hour_of_half_day(Some("Normal".to_string()), 5, 0).unwrap(),
            8
        );
        assert!(last_hour_of_half_day(Some("Mornings_Afternoons".to_string()), 5, 4).is_err());
    }
}
