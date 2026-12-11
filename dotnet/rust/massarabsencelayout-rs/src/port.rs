//! The Rust port of the pure string helpers in
//! `src/Pencil2.Infrastructure/ImportCenter/Readers/MassarAbsenceLayout.cs`.
//!
//! Worksheet and cell methods stay in C#: they take ClosedXML types. These
//! helpers still call `ImportNormalizer.Text`, `ToLatinDigits`, and `FoldArabic`,
//! so that behavior is part of the port.

#![forbid(unsafe_code)]

use unicode_general_category::{GeneralCategory, get_general_category};
use unicode_normalization::UnicodeNormalization;

/// First matching folded month name wins. `مايو` is May because it contains `ماي`.
const MONTH_NEEDLES: &[(&str, i64)] = &[
    ("شتنبر", 9),
    ("سبتمبر", 9),
    ("اكتوبر", 10),
    ("نونبر", 11),
    ("نوفمبر", 11),
    ("دجنبر", 12),
    ("ديسمبر", 12),
    ("يناير", 1),
    ("فبراير", 2),
    ("مارس", 3),
    ("ابريل", 4),
    ("ماي", 5),
    ("يونيو", 6),
    ("يوليوز", 7),
    ("يوليو", 7),
    ("غشت", 8),
    ("اغسطس", 8),
];

/// Port of `CanRead` (`MassarAbsenceLayout.cs`).
pub fn can_read(file_name: String) -> Result<bool, String> {
    if is_null_or_whitespace(&file_name) {
        return Ok(false);
    }
    let name = file_name_of(&file_name);
    if name.starts_with("~$") {
        return Ok(false);
    }
    Ok(extension_of(name).eq_ignore_ascii_case(".xlsx"))
}

/// Port of `IsStudentCode`. The .NET pattern is `^[A-Z]\d{9}$`: `\d` is Unicode
/// decimal digits, and `$` also matches before one trailing `\n`.
pub fn is_student_code(value: Option<String>) -> Result<bool, String> {
    let Some(value) = value else {
        return Ok(false);
    };
    if value.is_empty() {
        return Ok(false);
    }
    let mut chars = value.chars();
    let Some(first) = chars.next() else {
        return Ok(false);
    };
    if !first.is_ascii_uppercase() {
        return Ok(false);
    }
    let mut rest: Vec<char> = chars.collect();
    if rest.last() == Some(&'\n') {
        rest.pop();
    }
    Ok(rest.len() == 9 && rest.iter().copied().all(is_unicode_digit))
}

/// Port of `ParseArabicMonth`.
pub fn parse_arabic_month(text: Option<String>) -> Result<Option<i64>, String> {
    let Some(text) = text else {
        return Ok(None);
    };
    if is_null_or_whitespace(&text) {
        return Ok(None);
    }
    if let Some(month) = parse_int_integer(&to_latin_digits(&text))
        && (1..=12).contains(&month)
    {
        return Ok(Some(i64::from(month)));
    }
    let folded = to_lower_invariant(&fold_arabic(&text));
    for (needle, month) in MONTH_NEEDLES {
        if folded.contains(needle) {
            return Ok(Some(*month));
        }
    }
    Ok(None)
}

/// Port of `ExtractMonthFromFileName`. The first `_mois_<digits>` match is the
/// only one considered. Unicode digits make `int.TryParse` fail, so the call
/// returns null instead of keeping a leading ASCII prefix.
pub fn extract_month_from_file_name(path: Option<String>) -> Result<Option<String>, String> {
    let Some(path) = path else {
        return Ok(None);
    };
    if is_null_or_whitespace(&path) {
        return Ok(None);
    }
    Ok(month_in_file_name(file_name_of(&path)))
}

/// Port of `ExtractGuidFromFileName`. The capture keeps the filename's casing
/// and does not require a GUID version nibble.
pub fn extract_guid_from_file_name(path: Option<String>) -> Result<Option<String>, String> {
    let Some(path) = path else {
        return Ok(None);
    };
    if is_null_or_whitespace(&path) {
        return Ok(None);
    }
    Ok(guid_in_file_name(file_name_of(&path)))
}

/// Port of `CombineNames` (`ImportNormalizer.Text` on each part).
pub fn combine_names(
    part1: Option<String>,
    part2: Option<String>,
) -> Result<Option<String>, String> {
    let p1 = import_text(part1.as_deref());
    let p2 = import_text(part2.as_deref());
    if !p1.is_empty() && !p2.is_empty() {
        let mut joined = String::with_capacity(p1.len() + p2.len() + 1);
        joined.push_str(&p1);
        joined.push(' ');
        joined.push_str(&p2);
        return Ok(Some(joined));
    }
    if !p1.is_empty() {
        return Ok(Some(p1));
    }
    if !p2.is_empty() {
        return Ok(Some(p2));
    }
    Ok(None)
}

fn is_null_or_whitespace(value: &str) -> bool {
    value.is_empty() || value.chars().all(char::is_whitespace)
}

fn import_text(value: Option<&str>) -> String {
    let Some(raw) = value else {
        return String::new();
    };
    let stripped: String = raw.chars().filter(|ch| !is_bidi_mark(*ch)).collect();
    collapse_whitespace(&stripped)
}

fn is_bidi_mark(ch: char) -> bool {
    matches!(
        ch,
        '\u{200E}' | '\u{200F}' | '\u{202A}' | '\u{202B}' | '\u{202C}' | '\u{202D}' | '\u{202E}'
    )
}

fn collapse_whitespace(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    let mut pending_space = false;
    let mut started = false;
    for ch in value.chars() {
        if ch.is_whitespace() {
            if started {
                pending_space = true;
            }
            continue;
        }
        if pending_space {
            out.push(' ');
            pending_space = false;
        }
        out.push(ch);
        started = true;
    }
    out
}

fn to_latin_digits(value: &str) -> String {
    import_text(Some(value))
        .chars()
        .map(arabic_indic_to_latin)
        .collect()
}

fn arabic_indic_to_latin(ch: char) -> char {
    let code = ch as u32;
    let offset = if (0x0660..=0x0669).contains(&code) {
        code - 0x0660
    } else if (0x06F0..=0x06F9).contains(&code) {
        code - 0x06F0
    } else {
        return ch;
    };
    match offset {
        0 => '0',
        1 => '1',
        2 => '2',
        3 => '3',
        4 => '4',
        5 => '5',
        6 => '6',
        7 => '7',
        8 => '8',
        9 => '9',
        _ => ch,
    }
}

fn fold_arabic(value: &str) -> String {
    let mut raw = to_latin_digits(value);
    if raw.is_empty() {
        return raw;
    }
    raw = raw.replace(['\u{00A0}', '\u{202F}'], " ");
    raw = collapse_whitespace(&raw);
    let stripped: String = raw
        .nfd()
        .filter(|ch| get_general_category(*ch) != GeneralCategory::NonspacingMark)
        .filter(|ch| !is_arabic_mark_or_tatweel(*ch))
        .collect();
    let mut out = String::with_capacity(stripped.len());
    for ch in stripped.chars() {
        out.push(match ch {
            '\u{0623}' | '\u{0625}' | '\u{0622}' | '\u{0671}' => '\u{0627}',
            '\u{0624}' => '\u{0648}',
            '\u{0626}' | '\u{0649}' => '\u{064A}',
            '\u{0629}' => '\u{0647}',
            other => other,
        });
    }
    out
}

fn is_arabic_mark_or_tatweel(ch: char) -> bool {
    matches!(ch, '\u{0640}' | '\u{064B}'..='\u{065F}' | '\u{0670}')
}

fn to_lower_invariant(value: &str) -> String {
    value.chars().flat_map(char::to_lowercase).collect()
}

/// `int.TryParse` with `NumberStyles.Integer` and the invariant culture.
fn parse_int_integer(value: &str) -> Option<i32> {
    let value = value.trim();
    if value.is_empty() {
        return None;
    }
    let (negative, digits) = if let Some(rest) = value.strip_prefix('+') {
        (false, rest)
    } else if let Some(rest) = value.strip_prefix('-') {
        (true, rest)
    } else {
        (false, value)
    };
    if digits.is_empty() || !digits.bytes().all(|byte| byte.is_ascii_digit()) {
        return None;
    }
    let mut acc: i64 = 0;
    for byte in digits.bytes() {
        acc = acc
            .saturating_mul(10)
            .saturating_add(i64::from(byte - b'0'));
        if acc > i64::from(i32::MAX) + 1 {
            return None;
        }
    }
    if negative {
        if acc > i64::from(i32::MAX) + 1 {
            return None;
        }
        if acc == i64::from(i32::MAX) + 1 {
            return Some(i32::MIN);
        }
        return Some(-(acc as i32));
    }
    if acc > i64::from(i32::MAX) {
        return None;
    }
    Some(acc as i32)
}

fn file_name_of(path: &str) -> &str {
    let chars: Vec<(usize, char)> = path.char_indices().collect();
    if chars.is_empty() {
        return "";
    }
    let mut end = chars.len();
    while end > 0 && is_dir_sep(chars[end - 1].1) {
        end -= 1;
    }
    if end == 0 {
        return "";
    }
    let mut start = 0;
    for index in (0..end).rev() {
        if is_dir_sep(chars[index].1) {
            start = index + 1;
            break;
        }
    }
    if start >= end {
        return "";
    }
    let from = chars[start].0;
    let to = if end == chars.len() {
        path.len()
    } else {
        chars[end].0
    };
    &path[from..to]
}

fn is_dir_sep(ch: char) -> bool {
    ch == '\\' || ch == '/'
}

/// .NET `\d` is the Unicode decimal-digit category, not ASCII `[0-9]`.
fn is_unicode_digit(ch: char) -> bool {
    get_general_category(ch) == GeneralCategory::DecimalNumber
}

fn extension_of(name: &str) -> &str {
    let chars: Vec<(usize, char)> = name.char_indices().collect();
    if chars.last().is_some_and(|(_, ch)| *ch == '.') {
        return "";
    }
    for (index, ch) in chars.iter().rev() {
        if *ch == '.' {
            return &name[*index..];
        }
        if is_dir_sep(*ch) {
            break;
        }
    }
    ""
}

fn month_in_file_name(name: &str) -> Option<String> {
    let chars: Vec<char> = name.chars().collect();
    let needle = ['_', 'm', 'o', 'i', 's', '_'];
    let mut index = 0;
    while index + needle.len() <= chars.len() {
        let matched = chars[index..index + needle.len()]
            .iter()
            .zip(needle)
            .all(|(ch, expected)| ch.eq_ignore_ascii_case(&expected));
        if matched {
            let start = index + needle.len();
            let mut end = start;
            while end < chars.len() && is_unicode_digit(chars[end]) {
                end += 1;
            }
            if end > start {
                let token: String = chars[start..end].iter().collect();
                if let Some(month) = parse_int_integer(&token)
                    && (1..=12).contains(&month)
                {
                    return Some(month.to_string());
                }
                return None;
            }
        }
        index += 1;
    }
    None
}

fn guid_in_file_name(name: &str) -> Option<String> {
    let chars: Vec<char> = name.chars().collect();
    if chars.len() < 36 {
        return None;
    }
    for start in 0..=chars.len() - 36 {
        if is_guid_at(&chars[start..start + 36]) {
            return Some(chars[start..start + 36].iter().collect());
        }
    }
    None
}

fn is_guid_at(chars: &[char]) -> bool {
    let groups = [8usize, 4, 4, 4, 12];
    let mut index = 0;
    for (group_index, length) in groups.iter().enumerate() {
        if group_index > 0 {
            if chars[index] != '-' {
                return false;
            }
            index += 1;
        }
        for _ in 0..*length {
            if !chars[index].is_ascii_hexdigit() {
                return false;
            }
            index += 1;
        }
    }
    index == 36
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn can_read_accepts_massar_layouts_and_rejects_lock_files() {
        assert_eq!(can_read("export_abs_mois_10.xlsx".into()), Ok(true));
        assert_eq!(can_read("export_abs_mois_10.XLSX".into()), Ok(true));
        assert_eq!(
            can_read("C:\\Massar\\export_abs_classe_x_mois_.xlsx".into()),
            Ok(true)
        );
        assert_eq!(
            can_read("C:/Massar/~$/export_abs_etab_x_mois_.xlsx".into()),
            Ok(true)
        );
        assert_eq!(can_read("~$export_abs_mois_10.xlsx".into()), Ok(false));
        assert_eq!(
            can_read("C:\\Massar\\~$export_abs_mois_10.xlsx".into()),
            Ok(false)
        );
        assert_eq!(can_read("~~$export_abs_mois_10.xlsx".into()), Ok(true));
        assert_eq!(can_read(".xlsx".into()), Ok(true));
        assert_eq!(can_read("export_abs_mois_10.xlsx ".into()), Ok(false));
        assert_eq!(can_read("export_abs_mois_10.xlsx.".into()), Ok(false));
        assert_eq!(can_read("export_abs_mois_10.xls".into()), Ok(false));
        assert_eq!(can_read("export_abs_mois_10.xlsm".into()), Ok(false));
        assert_eq!(can_read("   ".into()), Ok(false));
        assert_eq!(can_read("غياب.xlsx".into()), Ok(true));
    }

    #[test]
    fn student_code_uses_unicode_digits_and_a_trailing_newline() {
        assert_eq!(is_student_code(Some("G123456789".into())), Ok(true));
        assert_eq!(is_student_code(Some("G123456789\n".into())), Ok(true));
        assert_eq!(is_student_code(Some("G123456789\r\n".into())), Ok(false));
        assert_eq!(is_student_code(Some("g123456789".into())), Ok(false));
        assert_eq!(is_student_code(Some("G١٢٣٤٥٦٧٨٩".into())), Ok(true));
        assert_eq!(is_student_code(Some("G۱۲۳۴۵۶۷۸۹".into())), Ok(true));
        assert_eq!(is_student_code(Some("G12345678".into())), Ok(false));
        assert_eq!(is_student_code(None), Ok(false));
        assert_eq!(is_student_code(Some(" G123456789".into())), Ok(false));
    }

    #[test]
    fn arabic_months_follow_dotnet_fold_and_substring_order() {
        assert_eq!(parse_arabic_month(Some("شتنبر".into())), Ok(Some(9)));
        assert_eq!(parse_arabic_month(Some("سبتمبر".into())), Ok(Some(9)));
        assert_eq!(parse_arabic_month(Some("أكتوبر".into())), Ok(Some(10)));
        assert_eq!(parse_arabic_month(Some("إكتوبر".into())), Ok(Some(10)));
        assert_eq!(parse_arabic_month(Some("آكتوبر".into())), Ok(Some(10)));
        assert_eq!(parse_arabic_month(Some("ٱكتوبر".into())), Ok(Some(10)));
        assert_eq!(parse_arabic_month(Some("أكـتوبر".into())), Ok(Some(10)));
        assert_eq!(parse_arabic_month(Some("أُكْتُوبر".into())), Ok(Some(10)));
        assert_eq!(parse_arabic_month(Some("نونبر".into())), Ok(Some(11)));
        assert_eq!(parse_arabic_month(Some("نوفمبر".into())), Ok(Some(11)));
        assert_eq!(parse_arabic_month(Some("دجنبر".into())), Ok(Some(12)));
        assert_eq!(parse_arabic_month(Some("ديسمبر".into())), Ok(Some(12)));
        assert_eq!(parse_arabic_month(Some("يناير".into())), Ok(Some(1)));
        assert_eq!(parse_arabic_month(Some("فبراير".into())), Ok(Some(2)));
        assert_eq!(parse_arabic_month(Some("مارس".into())), Ok(Some(3)));
        assert_eq!(parse_arabic_month(Some("أبريل".into())), Ok(Some(4)));
        assert_eq!(parse_arabic_month(Some("ماي".into())), Ok(Some(5)));
        assert_eq!(parse_arabic_month(Some("مايو".into())), Ok(Some(5)));
        assert_eq!(parse_arabic_month(Some("أفريل".into())), Ok(None));
        assert_eq!(parse_arabic_month(Some("يونيو".into())), Ok(Some(6)));
        assert_eq!(parse_arabic_month(Some("يوليوز".into())), Ok(Some(7)));
        assert_eq!(parse_arabic_month(Some("يوليو".into())), Ok(Some(7)));
        assert_eq!(parse_arabic_month(Some("غشت".into())), Ok(Some(8)));
        assert_eq!(parse_arabic_month(Some("أغسطس".into())), Ok(Some(8)));
        assert_eq!(parse_arabic_month(Some("09".into())), Ok(Some(9)));
        assert_eq!(parse_arabic_month(Some("+10".into())), Ok(Some(10)));
        assert_eq!(parse_arabic_month(Some("٠٩".into())), Ok(Some(9)));
        assert_eq!(parse_arabic_month(Some("۱۲".into())), Ok(Some(12)));
        assert_eq!(parse_arabic_month(Some("１".into())), Ok(None));
        assert_eq!(parse_arabic_month(Some("0".into())), Ok(None));
        assert_eq!(parse_arabic_month(Some("13".into())), Ok(None));
        assert_eq!(parse_arabic_month(Some("10.0".into())), Ok(None));
        assert_eq!(parse_arabic_month(Some("10 شتنبر".into())), Ok(Some(9)));
        assert_eq!(parse_arabic_month(Some("شتنبر يناير".into())), Ok(Some(9)));
        assert_eq!(parse_arabic_month(None), Ok(None));
    }

    #[test]
    fn file_name_month_and_guid_ignore_directories() {
        assert_eq!(
            extract_month_from_file_name(Some("export_abs_mois_09.xlsx".into())),
            Ok(Some("9".into()))
        );
        assert_eq!(
            extract_month_from_file_name(Some("export_abs_MOIS_07.xlsx".into())),
            Ok(Some("7".into()))
        );
        assert_eq!(
            extract_month_from_file_name(Some("export_abs_mois_0012.xlsx".into())),
            Ok(Some("12".into()))
        );
        assert_eq!(
            extract_month_from_file_name(Some("export_abs_mois_10_mois_11.xlsx".into())),
            Ok(Some("10".into()))
        );
        assert_eq!(
            extract_month_from_file_name(Some(
                "export_abs_classe_bc7abddf-5b85-4b5d-b848-15dfab6ef794_mois_.xlsx".into()
            )),
            Ok(None)
        );
        assert_eq!(
            extract_month_from_file_name(Some("C:\\Massar\\export_abs_mois_10\\notes.xlsx".into())),
            Ok(None)
        );
        assert_eq!(
            extract_month_from_file_name(Some("export_abs_mois_10٢.xlsx".into())),
            Ok(None)
        );
        assert_eq!(
            extract_month_from_file_name(Some("export_abs_mois_13.xlsx".into())),
            Ok(None)
        );
        assert_eq!(
            extract_guid_from_file_name(Some(
                "export_abs_classe_BC7ABDDF-5B85-4B5D-B848-15DFAB6EF794_mois_.xlsx".into()
            )),
            Ok(Some("BC7ABDDF-5B85-4B5D-B848-15DFAB6EF794".into()))
        );
        assert_eq!(
            extract_guid_from_file_name(Some(
                "C:\\cls\\bc7abddf-5b85-4b5d-b848-15dfab6ef794\\export_abs_mois_10.xlsx".into()
            )),
            Ok(None)
        );
        assert_eq!(
            extract_guid_from_file_name(Some("00000000-0000-0000-0000-000000000000.xlsx".into())),
            Ok(Some("00000000-0000-0000-0000-000000000000".into()))
        );
    }

    #[test]
    fn combine_names_collapses_whitespace_and_strips_bidi_marks() {
        assert_eq!(
            combine_names(Some("العلوي".into()), Some("محمد".into())),
            Ok(Some("العلوي محمد".into()))
        );
        assert_eq!(
            combine_names(Some("  العلوي  ".into()), Some("  محمد  ".into())),
            Ok(Some("العلوي محمد".into()))
        );
        assert_eq!(
            combine_names(Some("العلوي\nمحمد".into()), None),
            Ok(Some("العلوي محمد".into()))
        );
        assert_eq!(
            combine_names(Some("\u{200E}العلوي\u{200F}".into()), Some("محمد".into())),
            Ok(Some("العلوي محمد".into()))
        );
        assert_eq!(
            combine_names(Some("\u{202A}اسم\u{202C}".into()), Some("ثاني".into())),
            Ok(Some("اسم ثاني".into()))
        );
        assert_eq!(
            combine_names(Some("a  b".into()), Some("c".into())),
            Ok(Some("a b c".into()))
        );
        assert_eq!(combine_names(None, None), Ok(None));
        assert_eq!(combine_names(Some("   ".into()), Some("".into())), Ok(None));
        assert_eq!(
            combine_names(Some("فقط".into()), Some("".into())),
            Ok(Some("فقط".into()))
        );
    }
}
