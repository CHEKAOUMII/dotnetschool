//! Port of the pure CSV escaping helpers.

#![forbid(unsafe_code)]

fn has_formula_trigger(value: &str) -> bool {
    matches!(
        value.chars().next(),
        Some('=' | '+' | '-' | '@' | '\t' | '\r')
    )
}

/// Port of `EscapeCsvCell` (`src/Pencil2.Application/Timetable/TimetableCsvChangeReportExporter.cs:171`).
///
/// `delimiter` defaults to `","` in the source.
pub fn escape_csv_cell(value: Option<String>, delimiter: String) -> Result<String, String> {
    let Some(value) = value.filter(|value| !value.is_empty()) else {
        return Ok(String::new());
    };
    let mut sanitized = if has_formula_trigger(&value) {
        format!("'{value}")
    } else {
        value
    };
    let needs_quotes = sanitized.contains(&delimiter)
        || sanitized.contains('"')
        || sanitized.contains('\n')
        || sanitized.contains('\r')
        || sanitized.starts_with(' ')
        || sanitized.ends_with(' ');
    if needs_quotes {
        sanitized = format!("\"{}\"", sanitized.replace('"', "\"\""));
    }
    Ok(sanitized)
}

/// Port of `StartsWithFormulaTrigger` (`src/Pencil2.Application/Timetable/TimetableCsvChangeReportExporter.cs:203`).
pub fn starts_with_formula_trigger(value: String) -> Result<bool, String> {
    Ok(has_formula_trigger(&value))
}

#[cfg(test)]
mod tests {
    use super::{escape_csv_cell, starts_with_formula_trigger};

    #[test]
    fn detects_only_the_six_first_character_triggers() {
        for value in ["=x", "+x", "-x", "@x", "\tx", "\rx"] {
            assert_eq!(
                starts_with_formula_trigger(value.into()),
                Ok(true),
                "{value:?}"
            );
        }
        for value in ["", "\nx", " =x", "x=x"] {
            assert_eq!(
                starts_with_formula_trigger(value.into()),
                Ok(false),
                "{value:?}"
            );
        }
    }

    #[test]
    fn sanitizes_formula_triggers_before_csv_quoting() {
        assert_eq!(
            escape_csv_cell(Some("=1,2".into()), ",".into()),
            Ok("\"'=1,2\"".into())
        );
        assert_eq!(
            escape_csv_cell(Some("\tvalue".into()), ",".into()),
            Ok("'\tvalue".into())
        );
        assert_eq!(
            escape_csv_cell(Some("\rvalue".into()), ",".into()),
            Ok("\"'\rvalue\"".into())
        );
    }

    #[test]
    fn follows_rfc_quoting_and_edge_spaces_exactly() {
        assert_eq!(
            escape_csv_cell(Some("say \"hello\"".into()), ";".into()),
            Ok("\"say \"\"hello\"\"\"".into())
        );
        assert_eq!(
            escape_csv_cell(Some("a::b".into()), "::".into()),
            Ok("\"a::b\"".into())
        );
        assert_eq!(
            escape_csv_cell(Some("plain".into()), String::new()),
            Ok("\"plain\"".into())
        );
        assert_eq!(escape_csv_cell(None, ",".into()), Ok(String::new()));
    }
}
