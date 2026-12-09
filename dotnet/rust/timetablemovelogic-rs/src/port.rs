//! Port of the pure timetable move helpers.

#![forbid(unsafe_code)]

const PERIODS: [&str; 4] = ["H1", "H2", "H3", "H4"];
const DOTNET_MAX_STRING_REFERENCE_ARRAY_LENGTH: i64 = 0x7FEF_FFFF;

/// Port of `BuildSlotKey` (`src/Pencil2.Application/Timetable/TimetableMoveLogic.cs:13`).
pub fn build_slot_key(day: String, period_type: String, period: String) -> Result<String, String> {
    Ok(format!("{day}|{period_type}|{period}"))
}

/// Port of `GetConsecutivePeriods` (`src/Pencil2.Application/Timetable/TimetableMoveLogic.cs:25`).
///
/// `period_type` defaults to `null` in the source.
pub fn get_consecutive_periods(
    period_start: Option<String>,
    count: i64,
    period_type: Option<String>,
) -> Result<Vec<String>, String> {
    let _ = period_type;
    let Some(start) = period_start
        .as_deref()
        .and_then(|value| PERIODS.iter().position(|period| *period == value))
    else {
        return Ok(Vec::new());
    };
    if count <= 0 {
        return Ok(Vec::new());
    }
    if count > DOTNET_MAX_STRING_REFERENCE_ARRAY_LENGTH {
        return Err(
            "System.OutOfMemoryException: Array dimensions exceeded supported range.".into(),
        );
    }
    Ok(PERIODS[start..]
        .iter()
        .take(count.min(PERIODS.len() as i64) as usize)
        .map(ToString::to_string)
        .collect())
}

/// Port of `HasInternalGap` (`src/Pencil2.Application/Timetable/TimetableMoveLogic.cs:63`).
pub fn has_internal_gap(occupancy: Vec<bool>) -> Result<bool, String> {
    let Some(first) = occupancy.iter().position(|occupied| *occupied) else {
        return Ok(false);
    };
    let Some(last) = occupancy.iter().rposition(|occupied| *occupied) else {
        return Ok(false);
    };
    if last <= first {
        return Ok(false);
    }
    Ok(occupancy[first + 1..last].contains(&false))
}

#[cfg(test)]
mod tests {
    use super::{build_slot_key, get_consecutive_periods, has_internal_gap};

    #[test]
    fn builds_exact_slot_keys() {
        assert_eq!(
            build_slot_key("الاثنين".into(), "Morning".into(), "H1".into()),
            Ok("الاثنين|Morning|H1".into())
        );
    }

    #[test]
    fn consecutive_periods_are_exact_clamped_and_non_crossing() {
        assert_eq!(
            get_consecutive_periods(Some("H2".into()), 8, Some("Morning".into())),
            Ok(vec!["H2".into(), "H3".into(), "H4".into()])
        );
        assert_eq!(
            get_consecutive_periods(Some("h2".into()), 2, None),
            Ok(Vec::new())
        );
        assert_eq!(
            get_consecutive_periods(Some("H1".into()), 0, None),
            Ok(Vec::new())
        );
    }

    #[test]
    fn preserves_the_list_capacity_exception() {
        let error = get_consecutive_periods(Some("H1".into()), i32::MAX.into(), None);
        assert!(matches!(
            error,
            Err(message) if message.starts_with("System.OutOfMemoryException:")
        ));
    }

    #[test]
    fn finds_only_gaps_between_occupied_ends() {
        assert_eq!(
            has_internal_gap(vec![false, true, false, true, false]),
            Ok(true)
        );
        assert_eq!(has_internal_gap(vec![false, true, true, false]), Ok(false));
        assert_eq!(has_internal_gap(vec![]), Ok(false));
    }
}
