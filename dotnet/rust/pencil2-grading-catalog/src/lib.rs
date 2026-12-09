//! Pure-Rust port of `Pencil2.Domain.Grading.SubjectCatalog` and `CycleCodes`.

#![forbid(unsafe_code)]

pub const CYCLE_QUALIFIANT: &str = "secondary_qualifiant";
pub const CYCLE_COLLEGIAL: &str = "secondary_collegial";
pub const CYCLE_PRIMARY: &str = "primary";

pub fn is_known_cycle(cycle_code: Option<&str>) -> bool {
    matches!(
        cycle_code,
        Some(CYCLE_QUALIFIANT | CYCLE_COLLEGIAL | CYCLE_PRIMARY)
    )
}

pub const PASS_MARK: f64 = 10.0;
pub const SCALE_MAX: f64 = 20.0;

pub const MENTION_BANDS_QUALIFIANT: &[(&str, &str, f64, f64)] = &[
    ("excellent", "ممتاز", 16.0, 20.0),
    ("veryGood", "حسن جدا", 14.0, 16.0),
    ("good", "حسن", 12.0, 14.0),
    ("acceptable", "مقبول", 10.0, 12.0),
    ("weak", "ضعيف", 0.0, 10.0),
];

pub const GRADE_COMMENT_BANDS_QUALIFIANT: &[(&str, &str, f64, f64)] = &[
    ("excellent", "ممتاز", 16.0, 20.0),
    ("veryGood", "حسن جداً", 14.0, 16.0),
    ("good", "حسن", 12.0, 14.0),
    ("average", "متوسط", 10.0, 12.0),
    ("belowAverage", "دون المتوسط", 8.0, 10.0),
    ("weak", "ضعيف", 0.0, 8.0),
];

pub struct AbsenceRiskDefaults {
    pub risk_hours: f64,
    pub critical_hours: f64,
    pub saturation_hours: f64,
    pub rate_gain: f64,
    pub absence_weight: f64,
    pub discipline_weight: f64,
    pub discipline_gain: f64,
}

pub const DEFAULT_ABSENCE_RISK: AbsenceRiskDefaults = AbsenceRiskDefaults {
    risk_hours: 8.0,
    critical_hours: 24.0,
    saturation_hours: 24.0,
    rate_gain: 5.0,
    absence_weight: 0.6,
    discipline_weight: 0.4,
    discipline_gain: 20.0,
};

pub const RULE_SET_ACTIVE: &str = "active";
pub const ERR_RULES_INPUT_INVALID: &str = "RULES_INPUT_INVALID";
pub const ERR_REASON_REQUIRED: &str = "REASON_REQUIRED";
pub const ERR_INVALID_RULE_VERSION: &str = "INVALID_RULE_VERSION";
pub const ERR_COEFFICIENT_OUT_OF_RANGE: &str = "COEFFICIENT_OUT_OF_RANGE";
pub const ERR_EXAM_COUNT_OUT_OF_RANGE: &str = "EXAM_COUNT_OUT_OF_RANGE";
pub const ERR_SUBJECT_WEIGHT_OUT_OF_RANGE: &str = "SUBJECT_WEIGHT_OUT_OF_RANGE";

pub const ROLE_DEVELOPER: &str = "developer";
pub const ROLE_ADMIN: &str = "admin";
pub const ROLE_PRINCIPAL: &str = "principal";
pub const ROLE_SUPERVISOR: &str = "supervisor";
pub const ROLE_EXTERNAL_GUARDIAN: &str = "external-guardian";
pub const ROLE_INTERNAL_GUARDIAN: &str = "internal-guardian";
pub const ROLE_ADMIN_ASSISTANT: &str = "admin-assistant";
pub const ROLE_EDUCATIONAL_SPECIALIST: &str = "educational-specialist";
pub const ROLE_SOCIAL_SPECIALIST: &str = "social-specialist";
pub const ROLE_TEACHER: &str = "teacher";
pub const ROLE_VIEWER: &str = "viewer";

pub const ALLOWED_ROLES: &[&str] = &[
    ROLE_ADMIN,
    ROLE_PRINCIPAL,
    ROLE_SUPERVISOR,
    ROLE_EXTERNAL_GUARDIAN,
    ROLE_INTERNAL_GUARDIAN,
    ROLE_ADMIN_ASSISTANT,
    ROLE_EDUCATIONAL_SPECIALIST,
    ROLE_SOCIAL_SPECIALIST,
    ROLE_TEACHER,
    ROLE_VIEWER,
];

pub fn resolve_role(role: Option<&str>) -> String {
    let r = role.unwrap_or("").trim();
    if r.eq_ignore_ascii_case("director") || r.eq_ignore_ascii_case("staff") {
        ROLE_PRINCIPAL.to_string()
    } else {
        r.to_string()
    }
}

pub fn to_upper_invariant(s: &str) -> String {
    s.chars()
        .map(|ch| match ch {
            'ß' => 'ß',
            '\u{0130}' => '\u{0130}',
            '\u{0131}' => '\u{0131}',
            '\u{212A}' => 'K',
            _ if ch.to_uppercase().count() == 1 => ch.to_uppercase().next().unwrap_or(ch),
            _ => ch,
        })
        .collect()
}

pub fn to_lower_invariant(s: &str) -> String {
    s.chars()
        .map(|ch| match ch {
            '\u{0130}' => '\u{0130}',
            '\u{212A}' => 'k',
            _ if ch.to_lowercase().count() == 1 => ch.to_lowercase().next().unwrap_or(ch),
            _ => ch,
        })
        .collect()
}

fn collapse_whitespace(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut in_ws = false;
    for ch in s.chars() {
        if ch.is_whitespace() {
            if !out.is_empty() {
                in_ws = true;
            }
        } else {
            if in_ws {
                out.push(' ');
                in_ws = false;
            }
            out.push(ch);
        }
    }
    out
}

pub fn import_text(s: Option<&str>) -> String {
    let Some(raw) = s else {
        return String::new();
    };
    let stripped: String = raw
        .chars()
        .filter(|&ch| !matches!(ch, '\u{200E}' | '\u{200F}' | '\u{202A}'..='\u{202E}'))
        .collect();
    collapse_whitespace(&stripped)
}

pub fn to_latin_digits(s: Option<&str>) -> String {
    let text = import_text(s);
    if text.is_empty() {
        return text;
    }
    text.chars()
        .map(|ch| match ch {
            '\u{0660}'..='\u{0669}' => (b'0' + (ch as u32 - 0x0660) as u8) as char,
            '\u{06F0}'..='\u{06F9}' => (b'0' + (ch as u32 - 0x06F0) as u8) as char,
            _ => ch,
        })
        .collect()
}

fn is_nonspacing_mark_or_tatweel(ch: char) -> bool {
    matches!(
        ch,
        '\u{0300}'..='\u{036F}'
            | '\u{0483}'..='\u{0487}'
            | '\u{0591}'..='\u{05BD}'
            | '\u{05BF}'
            | '\u{05C1}'..='\u{05C2}'
            | '\u{05C4}'..='\u{05C5}'
            | '\u{05C7}'
            | '\u{0610}'..='\u{061A}'
            | '\u{0640}'
            | '\u{064B}'..='\u{065F}'
            | '\u{0670}'
            | '\u{06D6}'..='\u{06DC}'
            | '\u{06DF}'..='\u{06E4}'
            | '\u{06E7}'..='\u{06E8}'
            | '\u{06EA}'..='\u{06ED}'
            | '\u{FE00}'..='\u{FE0F}'
            | '\u{FE20}'..='\u{FE2F}'
    )
}

pub fn fold_arabic(s: Option<&str>) -> String {
    use unicode_normalization::UnicodeNormalization;

    let latin = to_latin_digits(s);
    if latin.is_empty() {
        return latin;
    }
    let spaced: String = latin
        .chars()
        .map(|ch| if matches!(ch, '\u{00A0}' | '\u{202F}') { ' ' } else { ch })
        .collect();
    let clean = collapse_whitespace(&spaced);
    let mut out = String::with_capacity(clean.len());
    for ch in clean.nfd() {
        if is_nonspacing_mark_or_tatweel(ch) {
            continue;
        }
        let mapped = match ch {
            'أ' | 'إ' | 'آ' | 'ٱ' => 'ا',
            'ؤ' => 'و',
            'ئ' | 'ى' => 'ي',
            'ة' => 'ه',
            _ => ch,
        };
        out.push(mapped);
    }
    out
}

pub fn push_dotnet_json_escaped(out: &mut String, s: &str) {
    use std::fmt::Write;
    out.push('"');
    let mut buf = [0u16; 2];
    for ch in s.chars() {
        match ch {
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            '\x08' => out.push_str("\\b"),
            '\x0c' => out.push_str("\\f"),
            '"' | '<' | '>' | '&' | '\'' | '+' | '`' => {
                let _ = write!(out, "\\u{:04X}", ch as u32);
            }
            c if c.is_ascii() && !c.is_control() => out.push(c),
            c => {
                for unit in c.encode_utf16(&mut buf).iter() {
                    let _ = write!(out, "\\u{unit:04X}");
                }
            }
        }
    }
    out.push('"');
}

pub const SUBJECT_CATALOG: &[(&str, &str)] = &[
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
        0x0009
            | 0x000A
            | 0x000B
            | 0x000C
            | 0x000D
            | 0x0020
            | 0x00A0
            | 0x1680
            | 0x2000..=0x200A
            | 0x2028
            | 0x2029
            | 0x202F
            | 0x205F
            | 0x3000
            | 0xFEFF
    )
}

pub fn normalize_lookup(value: &str) -> String {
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

pub fn is_non_exam_subject(subject_code: Option<&str>) -> bool {
    subject_code.is_some_and(|code| code.trim().eq_ignore_ascii_case("CONDUCT"))
}

pub fn resolve_code(subject_name: Option<&str>) -> Option<&'static str> {
    let raw = subject_name?;
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return None;
    }

    if let Some(&(code, _)) = SUBJECT_CATALOG
        .iter()
        .find(|&&(code, _)| code.eq_ignore_ascii_case(trimmed))
    {
        return Some(code);
    }

    let norm = normalize_lookup(raw);
    SUBJECT_CATALOG
        .iter()
        .find(|&&(_, label)| normalize_lookup(label) == norm)
        .map(|&(code, _)| code)
}

pub fn get_label(subject_code: Option<&str>) -> Option<&'static str> {
    let code = subject_code?;
    SUBJECT_CATALOG
        .iter()
        .find(|&&(candidate, _)| candidate.eq_ignore_ascii_case(code))
        .map(|&(_, label)| label)
}

fn has_any(class_name: &str, prefix: &str, tails: &[&str]) -> bool {
    class_name.split('\n').any(|line| {
        let lower = to_lower_invariant(line);
        let Some(pos) = lower.find(prefix) else {
            return false;
        };
        let rest = &lower[pos + prefix.len()..];
        tails.iter().any(|tail| rest.contains(tail))
    })
}

fn has_two_step(class_name: &str, first: &str, second: &str, third_chars: &[&str]) -> bool {
    class_name.split('\n').any(|line| {
        let lower = to_lower_invariant(line);
        let Some(p1) = lower.find(first) else {
            return false;
        };
        let rest1 = &lower[p1 + first.len()..];
        let Some(p2) = rest1.find(second) else {
            return false;
        };
        let rest2 = &rest1[p2 + second.len()..];
        third_chars.iter().any(|t| rest2.contains(t))
    })
}

fn compact_has_se_not_g(compact: &str, prefix: &str) -> bool {
    let Some(rest) = compact.strip_prefix(prefix) else {
        return false;
    };
    let mut idx = 0;
    while let Some(pos) = rest[idx..].find("SE") {
        let after = &rest[idx + pos + 2..];
        if after.chars().next().is_some_and(|ch| ch != 'G') {
            return true;
        }
        idx += pos + 1;
    }
    false
}

/// Detects the Moroccan qualifiant branch code from a class or section label.
pub fn detect_branch(class_name: Option<&str>) -> Option<&'static str> {
    let raw = class_name?;
    if raw.trim().is_empty() {
        return None;
    }

    let compact: String = to_upper_invariant(raw.trim())
        .chars()
        .filter(|&ch| !ch.is_whitespace() && ch != '-' && ch != '_')
        .collect();

    if let Some(rest) = compact.strip_prefix("2BAC") {
        if has_two_step(rest, "", "sm", &["a"]) {
            return Some("2BACSMA");
        }
        if has_two_step(rest, "", "sm", &["b"]) {
            return Some("2BACSMB");
        }
        if rest.contains("SVT") {
            return Some("2BACSVT");
        }
        if rest.contains("SP") {
            return Some("2BACSP");
        }
        if rest.contains("SGC") {
            return Some("2BACSGC");
        }
        if rest.contains("SEC")
            || compact
                .strip_prefix("2BACSE")
                .is_some_and(|after| !after.starts_with('G'))
        {
            return Some("2BACSEC");
        }
        if rest.contains("LET") {
            return Some("2BACLET");
        }
        if rest.contains("SH") {
            return Some("2BACSH");
        }
        if rest.contains("OA") {
            return Some("2BACAO");
        }
    }

    if has_two_step(raw, "ثانية", "رياضي", &["ا", "أ"]) {
        return Some("2BACSMA");
    }
    if has_two_step(raw, "ثانية", "رياضي", &["ب"]) {
        return Some("2BACSMB");
    }
    if has_any(raw, "ثانية", &["فيزيائ"]) {
        return Some("2BACSP");
    }
    if has_any(raw, "ثانية", &["حياة", "svt"]) {
        return Some("2BACSVT");
    }
    if has_any(raw, "ثانية", &["اقتصاد"]) {
        return Some("2BACSEC");
    }
    if has_any(raw, "ثانية", &["تدبير", "محاسب"]) {
        return Some("2BACSGC");
    }
    if has_any(raw, "ثانية", &["آداب", "أداب"]) {
        return Some("2BACLET");
    }
    if has_any(raw, "ثانية", &["إنسان", "انسان"]) {
        return Some("2BACSH");
    }
    if has_any(raw, "ثانية", &["أصيل", "اصيل"]) {
        return Some("2BACAO");
    }

    if let Some(rest) = compact.strip_prefix("1BAC") {
        if rest.contains("SM") {
            return Some("1BACSM");
        }
        if compact_has_se_not_g(&compact, "1BAC") || compact == "1BACSE" {
            return Some("1BACSE");
        }
        if rest.contains("SEG") {
            return Some("1BACSEG");
        }
        if rest.contains("SH") {
            return Some("1BACSH");
        }
    }

    if has_any(raw, "أولى", &["رياضي"]) {
        return Some("1BACSM");
    }
    if has_any(raw, "أولى", &["تجريب"]) {
        return Some("1BACSE");
    }
    if has_any(raw, "أولى", &["اقتصاد", "تدبير"]) {
        return Some("1BACSEG");
    }
    if has_any(raw, "أولى", &["آداب", "إنسان", "انسان"]) {
        return Some("1BACSH");
    }

    if compact.starts_with("TCS") {
        return Some("TCS");
    }
    if compact.starts_with("TCL") {
        return Some("TCLSH");
    }
    if has_any(raw, "جذع", &["علمي"]) {
        return Some("TCS");
    }
    if has_any(raw, "جذع", &["آداب", "إنسان", "انسان"]) {
        return Some("TCLSH");
    }

    None
}

/// Matches .NET Regex `\d` (Unicode General Category `Nd`).
#[inline]
pub fn is_unicode_decimal_digit(ch: char) -> bool {
    if ch.is_ascii_digit() {
        return true;
    }
    if ch.is_ascii() {
        return false;
    }
    // Unicode Decimal_Number (Nd) ranges up through U+1E959 + Mathematical Bold..Monospace Digits.
    // All standard Nd blocks have 10 consecutive code points 0..9.
    let c = ch as u32;
    matches!(
        c,
        0x0660..=0x0669
            | 0x06F0..=0x06F9
            | 0x07C0..=0x07C9
            | 0x0966..=0x096F
            | 0x09E6..=0x09EF
            | 0x0A66..=0x0A6F
            | 0x0AE6..=0x0AEF
            | 0x0B66..=0x0B6F
            | 0x0BE6..=0x0BEF
            | 0x0C66..=0x0C6F
            | 0x0CE6..=0x0CEF
            | 0x0D66..=0x0D6F
            | 0x0DE6..=0x0DEF
            | 0x0E50..=0x0E59
            | 0x0ED0..=0x0ED9
            | 0x0F20..=0x0F29
            | 0x1040..=0x1049
            | 0x1090..=0x1099
            | 0x17E0..=0x17E9
            | 0x1810..=0x1819
            | 0x1946..=0x194F
            | 0x19D0..=0x19D9
            | 0x1A80..=0x1A89
            | 0x1A90..=0x1A99
            | 0x1B50..=0x1B59
            | 0x1BB0..=0x1BB9
            | 0x1C40..=0x1C49
            | 0x1C50..=0x1C59
            | 0xA620..=0xA629
            | 0xA8D0..=0xA8D9
            | 0xA900..=0xA909
            | 0xA9D0..=0xA9D9
            | 0xA9F0..=0xA9F9
            | 0xAA50..=0xAA59
            | 0xABF0..=0xABF9
            | 0xFF10..=0xFF19
            | 0x104A0..=0x104A9
            | 0x10D30..=0x10D39
            | 0x11066..=0x1106F
            | 0x110F0..=0x110F9
            | 0x11136..=0x1113F
            | 0x111D0..=0x111D9
            | 0x112F0..=0x112F9
            | 0x11450..=0x11459
            | 0x114D0..=0x114D9
            | 0x11650..=0x11659
            | 0x116C0..=0x116C9
            | 0x11730..=0x11739
            | 0x118E0..=0x118E9
            | 0x11950..=0x11959
            | 0x11C50..=0x11C59
            | 0x11D50..=0x11D59
            | 0x11DA0..=0x11DA9
            | 0x16A60..=0x16A69
            | 0x16B50..=0x16B59
            | 0x1D7CE..=0x1D7FF
            | 0x1E140..=0x1E149
            | 0x1E2F0..=0x1E2F9
            | 0x1E950..=0x1E959
    )
}
