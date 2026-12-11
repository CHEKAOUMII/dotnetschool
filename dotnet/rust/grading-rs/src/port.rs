//! The Rust port of `src/Pencil2.Application/Grading/`.

#![forbid(unsafe_code)]

use unicode_normalization::UnicodeNormalization;

const ALIASES: &[(&str, &str)] = &[
    ("MATHEMATIQUES", "الرياضيات"),
    ("MATH", "الرياضيات"),
    ("MATHS", "الرياضيات"),
    ("SCIENCES MATHEMATIQUES", "الرياضيات"),
    ("SC MATH", "الرياضيات"),
    ("SC MATHS", "الرياضيات"),
    ("PHYSIQUE CHIMIE", "الفيزياء والكيمياء"),
    ("PHYSIQUE ET CHIMIE", "الفيزياء والكيمياء"),
    ("PHYSIQUE", "الفيزياء والكيمياء"),
    ("CHIMIE", "الفيزياء والكيمياء"),
    ("SC PHYSIQUE", "الفيزياء والكيمياء"),
    ("SC PHYS", "الفيزياء والكيمياء"),
    ("SCIENCES DE LA VIE ET DE LA TERRE", "علوم الحياة والأرض"),
    ("SC DE LA VIE ET DE LA TERRE", "علوم الحياة والأرض"),
    ("SVT", "علوم الحياة والأرض"),
    ("SCIENCES NATURELLES", "علوم الحياة والأرض"),
    ("SC NAT", "علوم الحياة والأرض"),
    ("SC VIE TERRE", "علوم الحياة والأرض"),
    ("PHILOSOPHIE", "الفلسفة"),
    ("PHILO", "الفلسفة"),
    ("LANGUE ARABE", "اللغة العربية"),
    ("ARABE", "اللغة العربية"),
    ("L ARABE", "اللغة العربية"),
    ("LANGUE FRANCAISE", "اللغة الفرنسية"),
    ("FRANCAIS", "اللغة الفرنسية"),
    ("FRANCAISE", "اللغة الفرنسية"),
    ("L FRANCAISE", "اللغة الفرنسية"),
    ("LANGUE ANGLAISE", "اللغة الإنجليزية"),
    ("ANGLAIS", "اللغة الإنجليزية"),
    ("ANGLAISE", "اللغة الإنجليزية"),
    ("LANGUE ANGLAIS", "اللغة الإنجليزية"),
    ("ENGLISH", "اللغة الإنجليزية"),
    ("L ANGLAISE", "اللغة الإنجليزية"),
    ("ESPAGNOL", "اللغة الإسبانية"),
    ("LANGUE ESPAGNOLE", "اللغة الإسبانية"),
    ("L ESPAGNOLE", "اللغة الإسبانية"),
    ("ALLEMAND", "اللغة الألمانية"),
    ("ITALIEN", "اللغة الإيطالية"),
    ("PORTUGAIS", "اللغة البرتغالية"),
    ("RUSSE", "اللغة الروسية"),
    ("CHINOIS", "اللغة الصينية"),
    ("EDUCATION ISLAMIQUE", "التربية الإسلامية"),
    ("INSTRUCTION ISLAMIQUE", "التربية الإسلامية"),
    ("ISLAMIQUE", "التربية الإسلامية"),
    ("ED ISLAMIQUE", "التربية الإسلامية"),
    ("INSTR ISLAMIQUE", "التربية الإسلامية"),
    (
        "EDUCATION PHYSIQUE ET SPORTIVE",
        "التربية البدنية والرياضية",
    ),
    ("ED PHYSIQUE ET SPORTIVE", "التربية البدنية والرياضية"),
    ("EDUCATION PHYSIQUE", "التربية البدنية"),
    ("ED PHYSIQUE", "التربية البدنية"),
    ("EPS", "التربية البدنية"),
    ("SPORT", "التربية البدنية"),
    ("HISTOIRE ET GEOGRAPHIE", "التاريخ والجغرافيا"),
    ("HISTOIRE GEOGRAPHIE", "التاريخ والجغرافيا"),
    ("HISTOIRE", "التاريخ والجغرافيا"),
    ("GEOGRAPHIE", "التاريخ والجغرافيا"),
    ("HIST GEO", "التاريخ والجغرافيا"),
    ("HIST ET GEO", "التاريخ والجغرافيا"),
    ("HIST GEOGRAPHIE", "التاريخ والجغرافيا"),
    ("INFORMATIQUE", "المعلوميات"),
    ("ECONOMIE GENERALE", "الاقتصاد العام والإحصاء"),
    ("ECONOMIE GENERALE ET STATISTIQUES", "الاقتصاد العام والإحصاء"),
    ("ECO GENERALE ET STATISTIQUES", "الاقتصاد العام والإحصاء"),
    ("SCIENCES ECONOMIQUES", "الاقتصاد العام والإحصاء"),
    ("ECONOMIE", "الاقتصاد العام والإحصاء"),
    (
        "ECONOMIE ET ORGANISATION ADMINISTRATIVE DES ENTREPRISES",
        "الاقتصاد والتنظيم الإداري للمقاولات",
    ),
    (
        "ECONOMIE ET ORGANISATION DES ENTREPRISES",
        "الاقتصاد والتنظيم الإداري للمقاولات",
    ),
    (
        "ECONOMIE ET ORGANISATION",
        "الاقتصاد والتنظيم الإداري للمقاولات",
    ),
    (
        "ECO ET ORG ADMIN ENTREPRISE",
        "الاقتصاد والتنظيم الإداري للمقاولات",
    ),
    ("ECO ET ORGANISATION", "الاقتصاد والتنظيم الإداري للمقاولات"),
    (
        "COMPTABILITE ET MATHEMATIQUES FINANCIERES",
        "المحاسبة والرياضيات المالية",
    ),
    ("COMPTA ET MATHS FINANCIERES", "المحاسبة والرياضيات المالية"),
    ("COMPTABILITE", "المحاسبة والرياضيات المالية"),
    ("INFORMATIQUE DE GESTION", "معلوميات التدبير"),
    ("DROIT", "القانون"),
    ("TRADUCTION", "الترجمة"),
    ("SCIENCES DE L'INGENIEUR", "علوم المهندس"),
    ("SCIENCES DE L INGENIEUR", "علوم المهندس"),
    ("SCIENCES INGENIEURS", "علوم المهندس"),
    ("SC DE L INGENIEUR", "علوم المهندس"),
    ("SI", "علوم المهندس"),
    ("ARTS APPLIQUES", "الفنون التطبيقية"),
    ("DESSIN", "الفنون التطبيقية"),
    ("BEAUX ARTS", "الفنون الجميلة"),
    ("ENSEIGNEMENT ORIGINEL", "التعليم الأصيل"),
    ("TECHNOLOGIE", "التكنولوجيا"),
    ("SCIENCES TECHNIQUES", "العلوم التقنية"),
    ("ELECTRONIQUE", "الإلكترونيك"),
    ("ELECTROTECHNIQUE", "الكهروتقنية"),
    ("MECANIQUE", "الميكانيك"),
    ("GENIE CIVIL", "الهندسة المدنية"),
    ("TOPOGRAPHIE", "الطوبوغرافيا"),
    ("AGRICULTURE", "الفلاحة"),
    ("AGROALIMENTAIRE", "الصناعة الغذائية"),
    ("TOURISME ET HOTELLERIE", "السياحة والفندقة"),
    ("TEXTILE", "النسيج"),
    ("BATIMENT", "البناء والأشغال العامة"),
    ("COUTURE", "الخياطة"),
    ("COIFFURE", "الحلاقة والتجميل"),
];

fn is_non_spacing_mark(ch: char) -> bool {
    let code = ch as u32;
    (0x0300..=0x036F).contains(&code)
        || (0x0610..=0x061A).contains(&code)
        || (0x064B..=0x065F).contains(&code)
        || code == 0x0670
}

fn to_upper_invariant_char(ch: char) -> char {
    if ch.is_ascii_lowercase() {
        return ch.to_ascii_uppercase();
    }
    let mut upper = ch.to_uppercase();
    match (upper.next(), upper.next()) {
        (Some(single), None) => single,
        // .NET char.ToUpperInvariant is 1-to-1 per UTF-16 char ('ß' stays 'ß').
        _ => ch,
    }
}

fn normalize_alias_key(value: &str) -> String {
    let upper: String = value.trim().chars().map(to_upper_invariant_char).collect();
    let mut kept = String::with_capacity(upper.len());
    for ch in upper.nfd() {
        if is_non_spacing_mark(ch) {
            continue;
        }
        kept.push(match ch {
            '\u{2018}' | '\u{2019}' | '\u{02BC}' => '\'',
            '_' | '-' | '.' => ' ',
            _ => ch,
        });
    }

    let mut out = String::with_capacity(kept.len());
    for part in kept.split(char::is_whitespace).filter(|s| !s.is_empty()) {
        if !out.is_empty() {
            out.push(' ');
        }
        out.push_str(part);
    }
    out
}

/// Port of `Parse` (`src/Pencil2.Application/Grading/LegacyAssessmentSuffix.cs:28`).
pub fn parse(subject: Option<String>) -> Result<Option<String>, String> {
    let Some(raw) = subject else {
        return Ok(None);
    };
    let value = raw.trim();
    if value.is_empty() || !value.ends_with(')') {
        return Ok(None);
    }

    let Some(open) = value[..value.len() - 1].rfind('(') else {
        return Ok(None);
    };
    let inner = value[open + 1..value.len() - 1].trim();

    if let Some(rest) = inner.strip_prefix("الأنشطة")
        && rest.trim() == "المندمجة"
    {
        return Ok(Some("ACTIVITIES".to_string()));
    }

    if let Some(rest) = inner.strip_prefix("الفرض")
        && rest.trim() == "الشفهي"
    {
        return Ok(Some("ORAL".to_string()));
    }

    if let Some(rest) = inner.strip_prefix("فرض") {
        let raw_digits = rest.trim();
        if !raw_digits.is_empty()
            && raw_digits
                .chars()
                .all(|ch| ch.is_ascii_digit() || ('\u{0660}'..='\u{0669}').contains(&ch))
        {
            let ascii_digits: String = raw_digits
                .chars()
                .map(|ch| {
                    if ('\u{0660}'..='\u{0669}').contains(&ch) {
                        char::from(b'0' + (ch as u32 - 0x0660) as u8)
                    } else {
                        ch
                    }
                })
                .collect();
            let number = ascii_digits.parse::<i32>().map_err(|_| {
                "System.OverflowException: Value was either too large or too small for an Int32."
                    .to_string()
            })?;
            return Ok((1..=4).contains(&number).then(|| format!("EXAM_{number}")));
        }
    }

    Ok(None)
}

/// Port of `ResolveCode` (`src/Pencil2.Application/Grading/MassarSubjectAliases.cs:19`).
pub fn resolve_code(raw_subject: Option<String>) -> Result<Option<String>, String> {
    let Some(raw) = raw_subject else {
        return Ok(None);
    };
    if raw.trim().is_empty() {
        return Ok(None);
    }

    if let Some(direct) = pencil2_grading_catalog::resolve_code(Some(&raw)) {
        return Ok(Some(direct.to_string()));
    }

    let key = normalize_alias_key(&raw);
    if key.is_empty() {
        return Ok(None);
    }

    for &(alias, label) in ALIASES {
        if alias == key {
            return Ok(pencil2_grading_catalog::resolve_code(Some(label)).map(str::to_string));
        }
    }

    Ok(None)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parse_legacy_suffixes_and_overflow() {
        assert_eq!(
            parse(Some("الرياضيات (فرض 1)".into())).unwrap().as_deref(),
            Some("EXAM_1")
        );
        assert_eq!(
            parse(Some("الرياضيات ( فرض  ٤ )  ".into()))
                .unwrap()
                .as_deref(),
            Some("EXAM_4")
        );
        assert_eq!(
            parse(Some("اللغة العربية (الفرض الشفهي)".into()))
                .unwrap()
                .as_deref(),
            Some("ORAL")
        );
        assert_eq!(
            parse(Some("الاجتماعيات (الأنشطة المندمجة)".into()))
                .unwrap()
                .as_deref(),
            Some("ACTIVITIES")
        );
        assert_eq!(parse(Some("الرياضيات (فرض 5)".into())).unwrap(), None);
        assert_eq!(parse(None).unwrap(), None);
        assert!(parse(Some("الرياضيات (فرض 99999999999)".into())).is_err());
    }

    #[test]
    fn resolve_code_handles_codes_labels_and_aliases() {
        assert_eq!(
            resolve_code(Some("  math  ".into())).unwrap().as_deref(),
            Some("MATH")
        );
        assert_eq!(
            resolve_code(Some("الرياضيات".into())).unwrap().as_deref(),
            Some("MATH")
        );
        assert_eq!(
            resolve_code(Some("PHYSIQUE-CHIMIE".into()))
                .unwrap()
                .as_deref(),
            Some("PHYSICS_CHEMISTRY")
        );
        assert_eq!(
            resolve_code(Some("FRANÇAIS".into())).unwrap().as_deref(),
            Some("FRENCH")
        );
        assert_eq!(
            resolve_code(Some("Sciences de l’ingénieur".into()))
                .unwrap()
                .as_deref(),
            Some("ENGINEERING_SCIENCES")
        );
        assert_eq!(resolve_code(Some("deßin".into())).unwrap(), None);
        assert_eq!(resolve_code(Some("MATH\u{20DD}".into())).unwrap(), None);
        assert_eq!(resolve_code(None).unwrap(), None);
    }
}
