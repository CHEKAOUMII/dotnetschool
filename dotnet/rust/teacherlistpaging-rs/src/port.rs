//! The Rust port of `src/Pencil2.Application/Teachers/TeacherListPaging.cs`.

#![forbid(unsafe_code)]

/// Port of `TotalPages` (`src/Pencil2.Application/Teachers/TeacherListPaging.cs:6`).
pub fn total_pages(count: i64, page_size: i64) -> Result<i64, String> {
    // INFALLIBLE: pure i32-wrapping pagination arithmetic matching C#.
    let c = count as i32;
    let p = page_size as i32;
    let size = p.max(1);
    let safe_count = c.max(0);
    let num = safe_count.wrapping_add(size).wrapping_sub(1);
    Ok(i64::from((num / size).max(1)))
}

/// Port of `ClampPage` (`src/Pencil2.Application/Teachers/TeacherListPaging.cs:12`).
pub fn clamp_page(page: i64, total_pages: i64) -> Result<i64, String> {
    // INFALLIBLE: pure i32 clamping matching C#.
    let p = page as i32;
    let total = total_pages as i32;
    Ok(i64::from(p.clamp(1, total.max(1))))
}
