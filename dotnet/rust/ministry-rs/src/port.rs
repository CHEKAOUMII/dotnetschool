//! The Rust port of `src/Pencil2.Application/ImportCenter/Ministry/`.
//!
//! Replace each `unimplemented!` with the port of the source function. Return `Err` where
//! the source throws or raises: the caller gets an error there too. After changing a
//! signature, run `rust-anything refresh` to regenerate the bindings. `rust-anything diff` checks
//! behavior against what the source recorded.

#![forbid(unsafe_code)]

use std::collections::HashMap;
use std::sync::OnceLock;

use serde_json::{Value, json};
use unicode_general_category::{GeneralCategory, get_general_category};
use unicode_normalization::UnicodeNormalization;

const GRADES: &[(&str, &str)] = &[
    (
        "PROF. DE L ENS. SECOND. QUALIFIE 1ER GR.",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الأولى",
    ),
    (
        "PROF. DE L ENS. SECOND. QUALIFIE 2EME GR.",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثانية",
    ),
    (
        "PROF. DE L ENS. SECOND. QUALIFIE 3EME GR.",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثالثة",
    ),
    (
        "PROF. DE L ENS. SECOND. QUALIFIE 1ER GR",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الأولى",
    ),
    (
        "PROF. DE L ENS. SECOND. QUALIFIE 2EME GR",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثانية",
    ),
    (
        "PROF. DE L ENS. SECOND. QUALIFIE 3EME GR",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثالثة",
    ),
    (
        "PROF. DE L ENS. SECOND. QUALIFIE 1ER GRADE",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الأولى",
    ),
    (
        "PROF. DE L ENS. SECOND. QUALIFIE 2EME GRADE",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثانية",
    ),
    (
        "PROF. DE L ENS. SECOND. QUALIFIE 3EME GRADE",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثالثة",
    ),
    (
        "PROF DE L ENS SECOND QUALIFIE 1ER GR",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الأولى",
    ),
    (
        "PROF DE L ENS SECOND QUALIFIE 2EME GR",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثانية",
    ),
    (
        "PROF DE L ENS SECOND QUALIFIE 3EME GR",
        "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثالثة",
    ),
    (
        "SPECIALISTE PEDAGOGIQUE DE 1EME GR",
        "متخصص تربوي – الدرجة الأولى",
    ),
    (
        "SPECIALISTE PEDAGOGIQUE DE 1ER GR",
        "متخصص تربوي – الدرجة الأولى",
    ),
    (
        "SPECIALISTE PEDAGOGIQUE DE 2EME GR",
        "متخصص تربوي – الدرجة الثانية",
    ),
    (
        "SPECIALISTE PEDAGOGIQUE DE 3EME GR",
        "متخصص تربوي – الدرجة الثالثة",
    ),
    (
        "SPECIALISTE PEDAGOGIQUE DE 1EME GRADE",
        "متخصص تربوي – الدرجة الأولى",
    ),
    (
        "SPECIALISTE PEDAGOGIQUE DE 2EME GRADE",
        "متخصص تربوي – الدرجة الثانية",
    ),
    (
        "SPECIALISTE PEDAGOGIQUE DE 3EME GRADE",
        "متخصص تربوي – الدرجة الثالثة",
    ),
    ("ADMINISTRATEUR PEDAGOGIQUE", "إداري تربوي"),
    (
        "ADMINISTRATEUR PEDAGOGIQUE GRADE PRINCIPAL",
        "إداري تربوي – درجة رئيسية",
    ),
    (
        "ADMINISTRATEUR PEDAGOGIQUE - GRADE PRINCIPAL",
        "إداري تربوي – درجة رئيسية",
    ),
    (
        "ADMINISTRATEUR PEDAGOGIQUE ECHELLE 11",
        "إداري تربوي – السلم 11",
    ),
    ("CADRE ADJOINT PEDAGOGIQUE", "إطار مساعد تربوي"),
    (
        "PROF. DE L ENS. PRIMAIRE 1ER GR.",
        "أستاذ التعليم الابتدائي – الدرجة الأولى",
    ),
    (
        "PROF. DE L ENS. PRIMAIRE 2EME GR.",
        "أستاذ التعليم الابتدائي – الدرجة الثانية",
    ),
    (
        "PROF. DE L ENS. PRIMAIRE 3EME GR.",
        "أستاذ التعليم الابتدائي – الدرجة الثالثة",
    ),
    (
        "PROF. DE L ENS. COL. QUALIFIE 1ER GR.",
        "أستاذ التعليم الإعدادي المؤهَّل – الدرجة الأولى",
    ),
    (
        "PROF. DE L ENS. COL. QUALIFIE 2EME GR.",
        "أستاذ التعليم الإعدادي المؤهَّل – الدرجة الثانية",
    ),
    (
        "PROF. DE L ENS. COL. QUALIFIE 3EME GR.",
        "أستاذ التعليم الإعدادي المؤهَّل – الدرجة الثالثة",
    ),
    (
        "INSPECTEUR DE L ENSEIGNEMENT SECONDAIRE",
        "مفتش التعليم الثانوي",
    ),
    ("DIRECTEUR D ETABLISSEMENT", "مدير مؤسسة"),
    ("CONSEILLER PEDAGOGIQUE", "مستشار تربوي"),
];

const CADRES: &[(&str, &str)] = &[
    (
        "PROFESSEUR DE L ENS SECONDAIRE QUALIFIE",
        "أستاذ التعليم الثانوي المؤهَّل",
    ),
    (
        "PROFESSEUR DE L ENSEIGNEMENT SECONDAIRE QUALIFIE",
        "أستاذ التعليم الثانوي المؤهَّل",
    ),
    (
        "PROF DE L ENS SECONDAIRE QUALIFIE",
        "أستاذ التعليم الثانوي المؤهَّل",
    ),
    (
        "PROFESSEUR DE L ENSEIG SECONDAIRE QUALIF",
        "أستاذ التعليم الثانوي المؤهَّل",
    ),
    (
        "PROFESSEUR DE L ENSEIG. SECONDAIRE QUALIF",
        "أستاذ التعليم الثانوي المؤهَّل",
    ),
    (
        "PROFESSEUR DE L ENSEIG. SECONDAIRE QUALIF.",
        "أستاذ التعليم الثانوي المؤهَّل",
    ),
    ("CADRE SPECIALISTE PEDAGOGIQUE", "إطار متخصص تربوي"),
    ("SPECIALISTE PEDAGOGIQUE", "متخصص تربوي"),
    ("ADMINISTRATEUR PEDAGOGIQUE", "إداري تربوي"),
    (
        "INSPECTEUR DE L ENSEIGNEMENT SECONDAIRE",
        "مفتش التعليم الثانوي",
    ),
    ("INSPECTEUR DE L ENS. SECONDAIRE", "مفتش التعليم الثانوي"),
    ("PROFESSEUR DE L ENS PRIMAIRE", "أستاذ التعليم الابتدائي"),
    (
        "PROFESSEUR DE L ENSEIGNEMENT PRIMAIRE",
        "أستاذ التعليم الابتدائي",
    ),
    (
        "PROFESSEUR DE L ENS SECONDAIRE COLLEGIAL",
        "أستاذ التعليم الإعدادي",
    ),
    ("CONSEILLER D ORIENTATION", "مستشار التوجيه"),
    ("DIRECTEUR D ETABLISSEMENT", "مدير مؤسسة"),
    ("PROF ENS SEC QUAL", "أستاذ التعليم الثانوي المؤهَّل"),
    ("PROF ENS SEC", "أستاذ التعليم الثانوي"),
    ("PROF ENS PRIM", "أستاذ التعليم الابتدائي"),
    ("PROF ENS COLL", "أستاذ التعليم الإعدادي"),
    ("ADM PED", "إداري تربوي"),
    ("CONS ORI", "مستشار التوجيه"),
    ("DIR ETB", "مدير مؤسسة"),
    ("INS ENS", "مفتش التعليم"),
];

const MARITAL: &[(&str, &str)] = &[
    ("CELIBATAIRE", "أعزب"),
    ("MARIE", "متزوج"),
    ("MARIE(E)", "متزوج"),
    ("DIVORCE", "مطلق"),
    ("VEUF", "أرمل"),
    ("VEUF(VE)", "أرمل"),
    ("1", "أعزب"),
    ("2", "متزوج"),
    ("3", "مطلق"),
    ("4", "أرمل"),
];

fn is_dotnet_ws(c: char) -> bool {
    matches!(
        get_general_category(c),
        GeneralCategory::SpaceSeparator
            | GeneralCategory::LineSeparator
            | GeneralCategory::ParagraphSeparator
    ) || matches!(
        c,
        '\u{0009}' | '\u{000A}' | '\u{000B}' | '\u{000C}' | '\u{000D}' | '\u{0085}'
    )
}

fn is_null_or_white(value: Option<&str>) -> bool {
    match value {
        None => true,
        Some(text) => text.chars().all(is_dotnet_ws),
    }
}

fn collapse_ws(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    let mut in_run = false;
    for c in value.chars() {
        if is_dotnet_ws(c) {
            if !in_run {
                out.push(' ');
                in_run = true;
            }
        } else {
            in_run = false;
            out.push(c);
        }
    }
    out
}

fn upper_invariant(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    for c in value.chars() {
        // Invariant simple uppercase: ß and dotless ı are unchanged. Rust expands both.
        if matches!(c, '\u{00DF}' | '\u{0131}') {
            out.push(c);
            continue;
        }
        let mut chars = c.to_uppercase();
        match chars.next() {
            None => out.push(c),
            Some(first) => {
                out.push(first);
                for extra in chars {
                    out.push(extra);
                }
            }
        }
    }
    out
}

fn is_bidi(c: char) -> bool {
    matches!(c, '\u{200E}' | '\u{200F}' | '\u{202A}'..='\u{202E}')
}

fn text_str(value: &str) -> String {
    let stripped: String = value.chars().filter(|c| !is_bidi(*c)).collect();
    collapse_ws(&stripped).trim().to_string()
}

fn latin_digit(c: char) -> char {
    let unit = u32::from(c);
    let base = if (0x0660..=0x0669).contains(&unit) {
        0x0660
    } else if (0x06F0..=0x06F9).contains(&unit) {
        0x06F0
    } else {
        return c;
    };
    match u8::try_from(unit - base) {
        Ok(offset) => char::from(b'0' + offset),
        Err(_) => c,
    }
}

fn to_latin_digits(value: Option<&str>) -> String {
    let Some(raw) = value else {
        return String::new();
    };
    let text = text_str(raw);
    if text.is_empty() {
        return String::new();
    }
    text.chars().map(latin_digit).collect()
}

/// `MinistryLabelTranslator.Normalize`: FormD, drop marks and `.` `'` `’` `` ` ``, invariant upper, collapse spaces.
fn ministry_key(value: Option<&str>) -> String {
    if is_null_or_white(value) {
        return String::new();
    }
    let Some(raw) = value else {
        return String::new();
    };
    let mut stripped = String::with_capacity(raw.len());
    for c in raw.nfd() {
        if get_general_category(c) == GeneralCategory::NonspacingMark
            || matches!(c, '.' | '\'' | '\u{2019}' | '`')
        {
            continue;
        }
        stripped.push(c);
    }
    collapse_ws(&upper_invariant(&stripped)).trim().to_string()
}

fn build_labels(rows: &[(&str, &str)]) -> HashMap<String, String> {
    let mut map = HashMap::new();
    for (french, arabic) in rows {
        let key = ministry_key(Some(french));
        if !key.is_empty() {
            map.entry(key).or_insert_with(|| (*arabic).to_string());
        }
    }
    map
}

fn grades() -> &'static HashMap<String, String> {
    static MAP: OnceLock<HashMap<String, String>> = OnceLock::new();
    MAP.get_or_init(|| build_labels(GRADES))
}

fn cadres() -> &'static HashMap<String, String> {
    static MAP: OnceLock<HashMap<String, String>> = OnceLock::new();
    MAP.get_or_init(|| build_labels(CADRES))
}

fn marital() -> &'static HashMap<String, String> {
    static MAP: OnceLock<HashMap<String, String>> = OnceLock::new();
    MAP.get_or_init(|| build_labels(MARITAL))
}

fn lookup(map: &HashMap<String, String>, french: Option<&str>) -> Option<String> {
    let key = ministry_key(french);
    if key.is_empty() {
        None
    } else {
        map.get(&key).cloned()
    }
}

fn normalize_code(code: Option<&str>) -> String {
    let normalized = to_latin_digits(code).trim().to_string();
    if (1..4).contains(&normalized.chars().count())
        && normalized.bytes().all(|b| b.is_ascii_digit())
    {
        format!("{normalized:0>4}")
    } else {
        normalized
    }
}

fn utf16_le(bytes: &[u8]) -> String {
    let (chunks, _) = bytes.as_chunks::<2>();
    let units: Vec<u16> = chunks
        .iter()
        .map(|pair| u16::from_le_bytes(*pair))
        .collect();
    String::from_utf16(&units).unwrap_or_default()
}

fn json_map(bytes: &[u8]) -> HashMap<String, String> {
    serde_json::from_str(&utf16_le(bytes)).unwrap_or_default()
}

fn discipline_labels() -> &'static HashMap<String, (String, String)> {
    static MAP: OnceLock<HashMap<String, (String, String)>> = OnceLock::new();
    MAP.get_or_init(|| {
        let french = json_map(include_bytes!("../data/discipline-fr.utf16"));
        let arabic = json_map(include_bytes!("../data/discipline-ar.utf16"));
        french
            .into_iter()
            .filter_map(|(code, fr)| arabic.get(&code).map(|ar| (code, (fr, ar.clone()))))
            .collect()
    })
}

fn labels_json(french: &str, arabic: &str) -> Value {
    json!({ "French": french, "Arabic": arabic })
}

/// Port of `GetLabels` (`src/Pencil2.Application/ImportCenter/Ministry/MinistryDisciplines.cs:76`).
pub fn get_labels(code: Option<String>) -> Result<Option<serde_json::Value>, String> {
    let key = normalize_code(code.as_deref());
    Ok(discipline_labels()
        .get(&key)
        .map(|(french, arabic)| labels_json(french, arabic)))
}

/// Port of `TranslateGrade` (`src/Pencil2.Application/ImportCenter/Ministry/MinistryLabels.cs:98`).
pub fn translate_grade(french: Option<String>) -> Result<Option<String>, String> {
    Ok(lookup(grades(), french.as_deref()))
}

/// Port of `TranslateCadre` (`src/Pencil2.Application/ImportCenter/Ministry/MinistryLabels.cs:100`).
pub fn translate_cadre(french: Option<String>) -> Result<Option<String>, String> {
    Ok(lookup(cadres(), french.as_deref()))
}

/// Port of `TranslateMaritalStatus` (`src/Pencil2.Application/ImportCenter/Ministry/MinistryLabels.cs:102`).
pub fn translate_marital_status(french: Option<String>) -> Result<Option<String>, String> {
    Ok(lookup(marital(), french.as_deref()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn accent_and_dots_match_the_first_grade() {
        let arabic = lookup(grades(), Some("prof. de l ens. second. qualifié 1er gr."));
        assert_eq!(
            arabic.as_deref(),
            Some("أستاذ التعليم الثانوي المؤهَّل – الدرجة الأولى")
        );
    }

    #[test]
    fn apostrophe_is_deleted_rather_than_turned_into_a_space() {
        assert_ne!(
            ministry_key(Some("PROF. DE L'ENS. SECOND. QUALIFIE 1ER GR.")),
            ministry_key(Some("PROF. DE L ENS. SECOND. QUALIFIE 1ER GR."))
        );
        assert!(lookup(grades(), Some("PROF. DE L'ENS. SECOND. QUALIFIE 1ER GR.")).is_none());
    }

    #[test]
    fn short_ascii_codes_are_padded_and_unknown_codes_stay_empty() {
        assert_eq!(normalize_code(Some("19")), "0019");
        assert_eq!(normalize_code(Some("٠٠١٩")), "0019");
        assert!(get_labels(Some("abcd".to_string())).unwrap().is_none());
        assert!(get_labels(None).unwrap().is_none());
    }

    #[test]
    fn marital_digits_and_accented_status_resolve() {
        assert_eq!(
            lookup(marital(), Some("célibataire")).as_deref(),
            Some("أعزب")
        );
        assert_eq!(lookup(marital(), Some("2")).as_deref(), Some("متزوج"));
    }
}
