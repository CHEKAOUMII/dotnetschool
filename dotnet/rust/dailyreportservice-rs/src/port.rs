//! The Rust port of `src/Pencil2.Application/Staff/DailyReportService.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{CYCLE_COLLEGIAL, CYCLE_PRIMARY, CYCLE_QUALIFIANT};

/// Port of `FormatCycleLabel` (`src/Pencil2.Application/Staff/DailyReportService.cs:107`).
pub fn format_cycle_label(cycle_code: Option<String>) -> Result<String, String> {
    let trimmed = cycle_code.as_deref().unwrap_or("").trim();
    let label = match trimmed {
        CYCLE_COLLEGIAL => "الثانوي الإعدادي",
        CYCLE_QUALIFIANT | "secondary_qualifying" => "الثانوي التأهيلي",
        CYCLE_PRIMARY => "الابتدائي",
        other => return Ok(other.to_string()),
    };
    Ok(label.to_string())
}
