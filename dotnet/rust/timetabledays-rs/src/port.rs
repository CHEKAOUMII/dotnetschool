//! Port of the pure `TimetableDays` exports.

#![forbid(unsafe_code)]

use unicode_normalization::UnicodeNormalization;

const MONDAY: &str = "الاثنين";
const TUESDAY: &str = "الثلاثاء";
const WEDNESDAY: &str = "الأربعاء";
const THURSDAY: &str = "الخميس";
const FRIDAY: &str = "الجمعة";
const SATURDAY: &str = "السبت";
const SUNDAY: &str = "الأحد";
const LOOKUP: &[&[&str]] = &[
    &[MONDAY, "monday", "mon"],
    &[TUESDAY, "tuesday", "tue"],
    &[WEDNESDAY, "wednesday", "wed"],
    &[THURSDAY, "thursday", "thu"],
    &[FRIDAY, "friday", "fri"],
    &[SATURDAY, "saturday", "sat"],
    &[SUNDAY, "sunday", "sun"],
];
const CANONICAL: [&str; 7] = [
    MONDAY, TUESDAY, WEDNESDAY, THURSDAY, FRIDAY, SATURDAY, SUNDAY,
];

fn simplify_arabic(value: &str) -> String {
    value
        .chars()
        .map(|ch| match ch {
            'أ' | 'إ' | 'آ' => 'ا',
            'ى' => 'ي',
            'ة' => 'ه',
            _ => ch,
        })
        .collect()
}

fn day_index_value(day: &str) -> Option<usize> {
    let Some(index) = LOOKUP
        .iter()
        .position(|aliases| aliases.iter().any(|alias| alias.eq_ignore_ascii_case(day)))
    else {
        return LOOKUP.iter().position(|aliases| {
            let simplified = simplify_arabic(day);
            aliases
                .iter()
                .any(|alias| alias.eq_ignore_ascii_case(&simplify_arabic(alias)))
                && aliases
                    .iter()
                    .any(|alias| simplify_arabic(alias) == simplified)
        });
    };
    Some(index)
}

fn normalize_internal(input: Option<&str>) -> Option<(&'static str, usize)> {
    let input = input?;
    let trimmed = input.trim();
    if trimmed.is_empty() {
        return None;
    }
    let normalized: String = trimmed.nfkc().collect();
    let index = day_index_value(&normalized)?;
    Some((CANONICAL[index], index))
}

/// Port of `IsKnownDay` (`src/Pencil2.Application/Timetable/TimetableDays.cs:75`).
pub fn is_known_day(day: Option<String>) -> Result<bool, String> {
    Ok(normalize_internal(day.as_deref()).is_some())
}

/// Port of `IsStandardDay` (`src/Pencil2.Application/Timetable/TimetableDays.cs:78`).
pub fn is_standard_day(day: Option<String>) -> Result<bool, String> {
    Ok(normalize_internal(day.as_deref()).is_some_and(|(day, _)| day != SUNDAY))
}

/// Port of `NormalizeDay` (`src/Pencil2.Application/Timetable/TimetableDays.cs:118`).
pub fn normalize_day(input: Option<String>) -> Result<String, String> {
    normalize_internal(input.as_deref()).map_or_else(
        || {
            Err(format!(
                "Pencil2.Application.Timetable.TimetableSpanException: Unrecognized or unsupported day name '{}'. Supported days are Monday through Saturday (الاثنين..السبت).",
                input.as_deref().unwrap_or_default()
            ))
        },
        |(day, _)| Ok(day.to_string()),
    )
}

/// Port of `DayIndex` (`src/Pencil2.Application/Timetable/TimetableDays.cs:153`).
pub fn day_index(arabic_day: Option<String>) -> Result<i64, String> {
    Ok(normalize_internal(arabic_day.as_deref()).map_or(-1, |(_, index)| index as i64))
}

#[cfg(test)]
mod tests {
    use super::{day_index, is_known_day, is_standard_day, normalize_day};

    #[test]
    fn recognizes_arabic_orthography_and_english_aliases() {
        assert_eq!(is_known_day(Some("الإثنين".into())), Ok(true));
        assert_eq!(is_known_day(Some("الاربعاء".into())), Ok(true));
        assert_eq!(is_known_day(Some("ｍｏｎ".into())), Ok(true));
        assert_eq!(is_standard_day(Some("الأحد".into())), Ok(false));
        assert_eq!(is_standard_day(Some("fri".into())), Ok(true));
    }

    #[test]
    fn requires_exact_days_after_only_the_csharp_folds() {
        assert_eq!(is_known_day(Some("الاِثْنَيْن".into())), Ok(false));
        assert_eq!(is_known_day(Some("الاثنينـ".into())), Ok(false));
        assert_eq!(day_index(None), Ok(-1));
        assert_eq!(day_index(Some("unknown".into())), Ok(-1));
    }

    #[test]
    fn normalizes_and_orders_all_days() {
        assert_eq!(normalize_day(Some("SUN".into())), Ok("الأحد".into()));
        assert_eq!(day_index(Some("thu".into())), Ok(3));
        let error = normalize_day(None);
        assert!(matches!(
            error,
            Err(message)
                if message.starts_with(
                    "Pencil2.Application.Timetable.TimetableSpanException:"
                )
        ));
    }
}
