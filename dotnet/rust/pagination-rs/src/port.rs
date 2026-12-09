//! The Rust port of `src/Pencil2.Application/Staff/Pagination.cs`.

#![forbid(unsafe_code)]

/// Port of `TotalPages` (`src/Pencil2.Application/Staff/Pagination.cs:16`).
pub fn total_pages(total: i64, page_size: i64) -> Result<i64, String> {
    let total = total as i32;
    let page_size = page_size as i32;
    if page_size < 1 {
        return Err("System.ArgumentOutOfRangeException: pageSize".to_string());
    }
    if total <= 0 {
        return Ok(1);
    }
    let pages = total
        .wrapping_sub(1)
        .wrapping_div(page_size)
        .wrapping_add(1);
    Ok(i64::from(pages))
}

/// Port of `ClampPage` (`src/Pencil2.Application/Staff/Pagination.cs:32`).
pub fn clamp_page(page: i64, total_pages: i64) -> Result<i64, String> {
    let page = page as i32;
    let total_pages = total_pages as i32;
    if total_pages < 1 {
        return Ok(1);
    }
    Ok(i64::from(page.max(1).min(total_pages)))
}

/// Port of `PageWindow` (`src/Pencil2.Application/Staff/Pagination.cs:60`).
pub fn page_window(
    page: i64,
    total_pages: i64,
    max_visible: i64,
) -> Result<Vec<Option<i64>>, String> {
    let page = page as i32;
    let total_pages = total_pages as i32;
    let max_visible = max_visible as i32;
    if max_visible < 1 {
        return Err("System.ArgumentOutOfRangeException: maxVisible".to_string());
    }
    if total_pages < 1 {
        return Ok(Vec::new());
    }

    let current = clamp_page(i64::from(page), i64::from(total_pages))? as i32;
    let mut start_page = 1_i32.max(current.wrapping_sub(max_visible / 2));
    let end_page = total_pages.min(start_page.wrapping_add(max_visible).wrapping_sub(1));
    if end_page.wrapping_sub(start_page) < max_visible.wrapping_sub(1) {
        start_page = 1_i32.max(end_page.wrapping_sub(max_visible).wrapping_add(1));
    }

    let mut window = Vec::new();
    if start_page > 1 {
        window.push(Some(1));
        if start_page > 2 {
            window.push(None);
        }
    }

    for p in start_page..=end_page {
        window.push(Some(i64::from(p)));
    }

    if end_page < total_pages {
        if end_page < total_pages.wrapping_sub(1) {
            window.push(None);
        }
        window.push(Some(i64::from(total_pages)));
    }

    Ok(window)
}
