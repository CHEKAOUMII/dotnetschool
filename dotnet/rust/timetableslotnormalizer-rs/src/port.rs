//! Port of the pure half-day slot-key predicate.

#![forbid(unsafe_code)]

/// Port of `IsHalfDaySlotKey` (`src/Pencil2.Application/Timetable/TimetableSlotNormalizer.cs:81`).
pub fn is_half_day_slot_key(slot_key: Option<String>) -> Result<bool, String> {
    let Some(slot_key) = slot_key else {
        return Ok(false);
    };
    if slot_key.trim().is_empty() {
        return Ok(false);
    }
    let units: Vec<u16> = slot_key.encode_utf16().collect();
    Ok(matches!(
        units.as_slice(),
        [first, digit]
            if (*first == u16::from(b'h') || *first == u16::from(b'H'))
                && (u16::from(b'1')..=u16::from(b'4')).contains(digit)
    ))
}

#[cfg(test)]
mod tests {
    use super::is_half_day_slot_key;

    #[test]
    fn accepts_only_two_ascii_code_units_without_trimming() {
        for value in ["H1", "h2", "H4"] {
            assert_eq!(
                is_half_day_slot_key(Some(value.into())),
                Ok(true),
                "{value}"
            );
        }
        for value in ["H0", "H5", "H8", " H1", "H1 ", "h١", "Ｈ１"] {
            assert_eq!(
                is_half_day_slot_key(Some(value.into())),
                Ok(false),
                "{value}"
            );
        }
        assert_eq!(is_half_day_slot_key(None), Ok(false));
    }

    #[test]
    fn rejects_empty_and_multi_code_unit_values() {
        for value in ["", "   ", "H11", "😀"] {
            assert_eq!(
                is_half_day_slot_key(Some(value.into())),
                Ok(false),
                "{value}"
            );
        }
    }
}
