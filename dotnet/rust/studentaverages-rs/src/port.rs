//! The Rust port of `src/Pencil2.Application/Grades/StudentAverages.cs`.

#![forbid(unsafe_code)]

fn round2(value: f64) -> f64 {
    (value * 100.0 + 0.5).floor() / 100.0
}

/// Port of `ComputeSemesterFirstAnnualAverage` (`src/Pencil2.Application/Grades/StudentAverages.cs:46`).
pub fn compute_semester_first_annual_average(
    term1: Option<f64>,
    term2: Option<f64>,
) -> Result<Option<f64>, String> {
    // INFALLIBLE: pure floating-point average and half-up rounding.
    Ok(match (term1, term2) {
        (Some(t1), Some(t2)) => Some(round2((t1 + t2) / 2.0)),
        (Some(t1), None) => Some(round2(t1)),
        (None, Some(t2)) => Some(round2(t2)),
        (None, None) => None,
    })
}
