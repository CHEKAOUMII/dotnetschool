//! The Rust port of `src/Pencil2.Domain/Grading/SubjectCatalog.cs`.

#![forbid(unsafe_code)]

const SUBJECT_CATALOG: &[(&str, &str)] = &[
    ("ARABIC", "اللغة العربية"),
    ("FRENCH", "اللغة الفرنسية"),
    ("ENGLISH", "اللغة الإنجليزية"),
    ("SPANISH", "اللغة الإسبانية"),
    ("GERMAN", "اللغة الألمانية"),
    ("ITALIAN", "اللغة الإيطالية"),
    ("PORTUGUESE", "اللغة البرتغالية"),
    ("RUSSIAN", "اللغة الروسية"),
    ("CHINESE", "اللغة الصينية"),
    ("FOREIGN_LANGUAGE_1", "اللغة الأجنبية الأولى"),
    ("FOREIGN_LANGUAGE_2", "اللغة الأجنبية الثانية"),
    ("HISTORY_GEOGRAPHY", "التاريخ والجغرافيا"),
    ("SOCIAL_STUDIES", "الاجتماعيات"),
    ("MATH", "الرياضيات"),
    ("EARTH_SCIENCES", "علوم الحياة والأرض"),
    ("PHYSICS_CHEMISTRY", "الفيزياء والكيمياء"),
    ("ISLAMIC_EDUCATION", "التربية الإسلامية"),
    ("PHYSICAL_EDUCATION", "التربية البدنية"),
    ("PHYSICAL_EDUCATION_SPORT", "التربية البدنية والرياضية"),
    ("CONDUCT", "المواظبة والسلوك"),
    ("COMPUTER_SCIENCE", "المعلوميات"),
    ("PHILOSOPHY", "الفلسفة"),
    ("TRANSLATION", "الترجمة"),
    ("LAW", "القانون"),
    ("ACCOUNTING_FINANCE", "المحاسبة والرياضيات المالية"),
    ("ECONOMICS_STATS", "الاقتصاد العام والإحصاء"),
    ("ECONOMICS_MANAGEMENT", "الاقتصاد والتنظيم الإداري للمقاولات"),
    ("MANAGEMENT_COMPUTER_SCIENCE", "معلوميات التدبير"),
    ("ENGINEERING_SCIENCES", "علوم المهندس"),
    ("DEEP_ACCOUNTING", "المحاسبة المعمقة"),
    ("QURAN_HADITH", "علوم القرآن والحديث"),
    ("FIQH", "الفقه وأصوله"),
    ("TAWHID_ISLAMIC_THOUGHT", "التوحيد والفكر الإسلامي"),
    ("APPLIED_ARTS", "الفنون التطبيقية"),
    ("FINE_ARTS", "الفنون الجميلة"),
    ("ORIGINAL_EDUCATION", "التعليم الأصيل"),
    ("TECHNOLOGY", "التكنولوجيا"),
    ("TECHNICAL_SCIENCES", "العلوم التقنية"),
    ("ELECTRONICS", "الإلكترونيك"),
    ("ELECTROTECHNICS", "الكهروتقنية"),
    ("MECHANICS", "الميكانيك"),
    ("CIVIL_ENGINEERING", "الهندسة المدنية"),
    ("TOPOGRAPHY", "الطوبوغرافيا"),
    ("AGRICULTURE", "الفلاحة"),
    ("AGROFOOD", "الصناعة الغذائية"),
    ("TOURISM_HOSPITALITY", "السياحة والفندقة"),
    ("TEXTILE", "النسيج"),
    ("CONSTRUCTION", "البناء والأشغال العامة"),
    ("SEWING", "الخياطة"),
    ("HAIRDRESSING", "الحلاقة والتجميل"),
];

fn is_js_whitespace(code: u32) -> bool {
    matches!(
        code,
        0x0009 | 0x000A | 0x000B | 0x000C | 0x000D | 0x0020 | 0x00A0 | 0x1680 | 0x2000
            ..=0x200A | 0x2028 | 0x2029 | 0x202F | 0x205F | 0x3000 | 0xFEFF
    )
}

fn normalize_lookup(value: &str) -> String {
    if value.is_empty() {
        return String::new();
    }

    let mut kept = String::with_capacity(value.len());
    for raw_ch in value.chars() {
        let ch = match raw_ch {
            'A'..='Z' => (raw_ch as u8 + 32) as char,
            '\u{212A}' => 'k',
            _ => raw_ch,
        };
        let code = ch as u32;
        if (0x0610..=0x061A).contains(&code)
            || (0x064B..=0x065F).contains(&code)
            || code == 0x0670
            || code == 0x0640
        {
            continue;
        }
        let mapped = match code {
            0x0622 | 0x0623 | 0x0625 | 0x0671 => '\u{0627}',
            0x0629 => '\u{0647}',
            0x0649 => '\u{064A}',
            0x0660..=0x0669 => char::from(b'0' + (code - 0x0660) as u8),
            _ => ch,
        };
        let m = mapped as u32;
        if (0x0600..=0x06FF).contains(&m)
            || mapped.is_ascii_lowercase()
            || mapped.is_ascii_digit()
            || is_js_whitespace(m)
        {
            kept.push(mapped);
        } else {
            kept.push(' ');
        }
    }

    let mut out = String::with_capacity(kept.len());
    let mut pending = false;
    for ch in kept.chars() {
        if is_js_whitespace(ch as u32) {
            if !out.is_empty() {
                pending = true;
            }
            continue;
        }
        if pending {
            out.push(' ');
            pending = false;
        }
        out.push(ch);
    }
    out
}

/// Port of `IsNonExamSubject` (`src/Pencil2.Domain/Grading/SubjectCatalog.cs:76`).
pub fn is_non_exam_subject(subject_code: Option<String>) -> Result<bool, String> {
    Ok(subject_code.is_some_and(|code| code.trim().eq_ignore_ascii_case("CONDUCT")))
}

/// Port of `ResolveCode` (`src/Pencil2.Domain/Grading/SubjectCatalog.cs:90`).
pub fn resolve_code(subject_name: Option<String>) -> Result<Option<String>, String> {
    let Some(raw) = subject_name else {
        return Ok(None);
    };
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Ok(None);
    }

    if let Some(&(code, _)) = SUBJECT_CATALOG
        .iter()
        .find(|&&(code, _)| code.eq_ignore_ascii_case(trimmed))
    {
        return Ok(Some(code.to_string()));
    }

    let norm = normalize_lookup(&raw);
    Ok(SUBJECT_CATALOG
        .iter()
        .find(|&&(_, label)| normalize_lookup(label) == norm)
        .map(|&(code, _)| code.to_string()))
}

/// Port of `GetLabel` (`src/Pencil2.Domain/Grading/SubjectCatalog.cs:107`).
pub fn get_label(subject_code: Option<String>) -> Result<Option<String>, String> {
    let Some(code) = subject_code else {
        return Ok(None);
    };
    Ok(SUBJECT_CATALOG
        .iter()
        .find(|&&(candidate, _)| candidate.eq_ignore_ascii_case(&code))
        .map(|&(_, label)| label.to_string()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn non_exam_and_resolve_code_match_contract() {
        assert!(is_non_exam_subject(Some("  conduct ".into())).unwrap());
        assert!(!is_non_exam_subject(Some("MATH".into())).unwrap());
        assert!(!is_non_exam_subject(None).unwrap());

        assert_eq!(
            resolve_code(Some("  physics_chemistry ".into()))
                .unwrap()
                .as_deref(),
            Some("PHYSICS_CHEMISTRY")
        );
        assert_eq!(
            resolve_code(Some("  أَلرِّيَاضِيَّات  ".into()))
                .unwrap()
                .as_deref(),
            Some("MATH")
        );
        assert_eq!(resolve_code(Some("   ".into())).unwrap(), None);
        assert_eq!(resolve_code(None).unwrap(), None);
    }

    #[test]
    fn get_label_is_case_insensitive_and_untrimmed() {
        assert_eq!(
            get_label(Some("math".into())).unwrap().as_deref(),
            Some("الرياضيات")
        );
        assert_eq!(get_label(Some(" math ".into())).unwrap(), None);
        assert_eq!(get_label(None).unwrap(), None);
    }
}
