//! The Rust port of `src/Pencil2.Application/Profile/GuidanceAnalysis.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{CYCLE_QUALIFIANT, detect_branch, normalize_lookup};
use serde_json::{Map, Value, json};

const LITERARY_KEYS: &[&str] = &[
    "lit_arabic",
    "lit_french",
    "lit_english",
    "lit_philosophy",
    "lit_history",
];

const SCIENCE_KEYS: &[&str] = &["sci_math", "sci_physics", "sci_svt"];

fn map_branch_to_stream(branch: &str) -> Option<&'static str> {
    match branch {
        "TCS" => Some("tc_sci"),
        "TCLSH" => Some("tc_lit"),
        "1BACSM" => Some("sm_a"),
        "1BACSE" => Some("se"),
        "1BACSEG" => Some("eco"),
        "1BACSH" => Some("sh"),
        "2BACSMA" => Some("sm_a"),
        "2BACSMB" => Some("sm_b"),
        "2BACSP" => Some("sp"),
        "2BACSVT" => Some("svt"),
        "2BACSEC" => Some("eco"),
        "2BACSGC" => Some("gc"),
        "2BACLET" => Some("lettres"),
        "2BACSH" => Some("sh"),
        "2BACAO" => Some("other"),
        _ => None,
    }
}

fn is_science_stream(stream: &str) -> bool {
    matches!(
        stream,
        "tc_sci" | "sm_a" | "sm_b" | "sp" | "svt" | "se" | "eco" | "gc" | "tech"
    )
}

fn is_literary_stream(stream: &str) -> bool {
    matches!(stream, "tc_lit" | "lettres" | "sh")
}

fn matches_optional_space_2(haystack: &str, a: &str, b: &str) -> bool {
    let mut start = 0;
    while let Some(pos) = haystack[start..].find(a) {
        let after = &haystack[start + pos + a.len()..];
        let trimmed = after.strip_prefix(' ').unwrap_or(after);
        if trimmed.starts_with(b) {
            return true;
        }
        start += pos + 1;
    }
    false
}

fn matches_optional_space_3(haystack: &str, a: &str, b: &str, c: &str) -> bool {
    let mut start = 0;
    while let Some(pos) = haystack[start..].find(a) {
        let after_a = &haystack[start + pos + a.len()..];
        let after_ws1 = after_a.strip_prefix(' ').unwrap_or(after_a);
        if let Some(after_b) = after_ws1.strip_prefix(b) {
            let after_ws2 = after_b.strip_prefix(' ').unwrap_or(after_b);
            if after_ws2.starts_with(c) {
                return true;
            }
        }
        start += pos + 1;
    }
    false
}

fn is_dotnet_word_char(ch: char) -> bool {
    ch.is_alphanumeric() || ch == '_'
}

fn has_word_phys(haystack: &str) -> bool {
    let needle = "phys";
    let mut start = 0;
    while let Some(pos) = haystack[start..].find(needle) {
        let abs = start + pos;
        let left_ok = haystack[..abs]
            .chars()
            .next_back()
            .is_none_or(|c| !is_dotnet_word_char(c));
        let right_ok = haystack[abs + needle.len()..]
            .chars()
            .next()
            .is_none_or(|c| !is_dotnet_word_char(c));
        if left_ok && right_ok {
            return true;
        }
        start = abs + 1;
    }
    false
}

fn matches_subject_key(normalized: &str, key: &str) -> bool {
    match key {
        "lit_arabic" => {
            (normalized.contains("عرب") || normalized.contains("arabe"))
                && !(normalized.contains("مغرب")
                    || normalized.contains("تاريخ")
                    || normalized.contains("جغراف"))
        }
        "lit_french" => {
            normalized.contains("فرنس")
                || normalized.contains("franc")
                || matches_optional_space_2(normalized, "اجنبيه", "اول")
                || matches_optional_space_3(normalized, "langue", "etrangere", "prem")
                || matches_optional_space_2(normalized, "premiere", "langue")
        }
        "lit_english" => {
            normalized.contains("انجلي")
                || normalized.contains("anglais")
                || normalized.contains("english")
                || matches_optional_space_2(normalized, "اجنبيه", "ثان")
                || matches_optional_space_3(normalized, "langue", "etrangere", "deux")
                || matches_optional_space_2(normalized, "deuxieme", "langue")
        }
        "lit_philosophy" => normalized.contains("فلسف") || normalized.contains("philo"),
        "lit_history" => {
            (normalized.contains("تاريخ")
                || normalized.contains("جغراف")
                || normalized.contains("اجتماعي")
                || normalized.contains("histoire")
                || normalized.contains("geograph")
                || normalized.contains("social"))
                && !(normalized.contains("اقتصاد") || normalized.contains("اسلام"))
        }
        "sci_math" => {
            (normalized.contains("رياض") || normalized.contains("math"))
                && !(normalized.contains("مالي")
                    || normalized.contains("phys")
                    || normalized.contains("فيزي")
                    || normalized.contains("اقتصاد"))
        }
        "sci_physics" => {
            normalized.contains("فيزي")
                || normalized.contains("كيمياء")
                || normalized.contains("physique")
                || normalized.contains("chimie")
                || has_word_phys(normalized)
        }
        "sci_svt" => {
            normalized.contains("حياه")
                || normalized.contains("ارض")
                || normalized.contains("svt")
                || normalized.contains("sciences de la vie")
                || normalized.contains("vie et de la terre")
                || normalized.contains("طبيع")
        }
        _ => false,
    }
}

fn parse_json_f64(value: &Value) -> Result<Option<f64>, String> {
    match value {
        Value::Null => Ok(None),
        Value::Number(n) => Ok(n.as_f64()),
        Value::Object(map) => match map.get("$num").and_then(Value::as_str) {
            Some("NaN") => Ok(Some(f64::NAN)),
            Some("Infinity") => Ok(Some(f64::INFINITY)),
            Some("-Infinity") => Ok(Some(f64::NEG_INFINITY)),
            Some("-0") => Ok(Some(-0.0)),
            _ => Err("invalid $num object".to_string()),
        },
        _ => Err("expected number or null".to_string()),
    }
}

fn average_group(values: &Map<String, Value>, keys: &[&str]) -> Result<Option<f64>, String> {
    let mut sum = 0.0_f64;
    let mut count = 0_usize;
    for &key in keys {
        if let Some(raw_val) = values.get(key)
            && let Some(num) = parse_json_f64(raw_val)?
            && num.is_finite()
            && (0.0..=20.0).contains(&num)
        {
            sum += num;
            count += 1;
        }
    }
    if count == 0 {
        Ok(None)
    } else {
        Ok(Some(sum / count as f64))
    }
}

fn format_f2(number: f64) -> String {
    let rounded = (number * 100.0).round() / 100.0;
    let clean = if rounded == 0.0 { 0.0 } else { rounded };
    format!("{clean:.2}")
}

fn result_json(
    applicable: bool,
    alignment_score: Option<f64>,
    stream: Option<&str>,
    averages: (Option<f64>, Option<f64>),
    tone: &str,
    title: &str,
    body: String,
) -> Value {
    json!({
        "Applicable": applicable,
        "AlignmentScore": alignment_score,
        "Stream": stream,
        "LiteraryAverage": averages.0,
        "ScienceAverage": averages.1,
        "Tone": tone,
        "Title": title,
        "Body": body,
    })
}

fn for_family(
    stream: &str,
    literary: f64,
    science: f64,
    advantage: f64,
    scientific: bool,
) -> Value {
    let family = if scientific {
        "العلمية"
    } else {
        "الأدبية"
    };
    let higher = if scientific {
        "الأدبية"
    } else {
        "العلمية"
    };
    let own = if scientific { science } else { literary };
    let other = if scientific { literary } else { science };

    if advantage >= 1.5 {
        return result_json(
            true,
            Some(88.0),
            Some(stream),
            (Some(literary), Some(science)),
            "good",
            &format!("انسجام جيد مع الشعبة {family}"),
            format!(
                "معدل المواد {family} ({}) أعلى من {higher} ({}) — النتائج تدعم الشعبة الحالية.",
                format_f2(own),
                format_f2(other),
            ),
        );
    }
    if advantage >= 0.0 {
        return result_json(
            true,
            Some(72.0),
            Some(stream),
            (Some(literary), Some(science)),
            "good",
            &format!("انسجام مقبول مع الشعبة {family}"),
            format!("المواد {family} قريبة من {higher}. يُستحسن تعزيز المواد {family} الأساسية."),
        );
    }
    if advantage >= -2.0 {
        return result_json(
            true,
            Some(48.0),
            Some(stream),
            (Some(literary), Some(science)),
            "warn",
            "انسجام ضعيف نسبياً",
            format!(
                "معدل المواد {higher} ({}) أعلى من {family} ({}). راجع مدى ملاءمة الشعبة {family} الحالية.",
                format_f2(other),
                format_f2(own),
            ),
        );
    }
    let body = if scientific {
        "النتائج الأدبية أعلى بكثير. يُفضّل دراسة إعادة التوجيه نحو شعبة أدبية أو علوم إنسانية."
    } else {
        "النتائج العلمية أعلى بكثير. يُفضّل دراسة إعادة التوجيه نحو شعبة علمية."
    };
    result_json(
        true,
        Some(28.0),
        Some(stream),
        (Some(literary), Some(science)),
        "danger",
        "عدم انسجام واضح",
        body.to_string(),
    )
}

/// Port of `StreamForSection` (`src/Pencil2.Application/Profile/GuidanceAnalysis.cs:39`).
pub fn stream_for_section(section: Option<String>) -> Result<Option<String>, String> {
    let branch = detect_branch(section.as_deref());
    Ok(branch
        .and_then(map_branch_to_stream)
        .map(ToString::to_string))
}

/// Port of `MatchSubjects` (`src/Pencil2.Application/Profile/GuidanceAnalysis.cs:45`).
pub fn match_subjects(subject_averages: Value) -> Result<Value, String> {
    let obj = subject_averages.as_object().ok_or_else(|| {
        "System.NullReferenceException: Object reference not set to an instance of an object."
            .to_string()
    })?;

    let keys = [
        "lit_arabic",
        "lit_french",
        "lit_english",
        "lit_philosophy",
        "lit_history",
        "sci_math",
        "sci_physics",
        "sci_svt",
    ];

    let mut matches: Map<String, Value> = Map::new();
    for key in keys {
        let mut best: Option<(String, usize, f64)> = None;
        for (subject, raw_avg) in obj {
            let normalized = normalize_lookup(subject);
            let Some(avg) = parse_json_f64(raw_avg)? else {
                continue;
            };
            if !avg.is_finite() || !matches_subject_key(&normalized, key) {
                continue;
            }
            let utf16_len = subject.encode_utf16().count();
            if best
                .as_ref()
                .is_none_or(|(_, existing_len, _)| utf16_len > *existing_len)
            {
                best = Some((subject.clone(), utf16_len, avg));
            }
        }
        if let Some((subject, _, average)) = best {
            matches.insert(
                key.to_string(),
                json!({ "Subject": subject, "Average": average }),
            );
        }
    }

    Ok(Value::Object(matches))
}

/// Port of `Analyze` (`src/Pencil2.Application/Profile/GuidanceAnalysis.cs:67`).
pub fn analyze(
    cycle: Option<String>,
    stream: Option<String>,
    values: Value,
) -> Result<Value, String> {
    let obj = values
        .as_object()
        .ok_or_else(|| "System.ArgumentNullException: dictionary".to_string())?;

    let literary = average_group(obj, LITERARY_KEYS)?;
    let science = average_group(obj, SCIENCE_KEYS)?;

    if cycle.as_deref() != Some(CYCLE_QUALIFIANT) {
        return Ok(result_json(
            false,
            None,
            stream.as_deref(),
            (literary, science),
            "neutral",
            "التوجيه حسب الشعب خاص بالسلك التأهيلي",
            "تحليل الانسجام مع الشعب يعتمد شعب السلك الثانوي التأهيلي، ولا ينطبق على السلك الحالي."
                .to_string(),
        ));
    }

    let stream_blank = stream.as_deref().is_none_or(|s| s.trim().is_empty());
    if stream_blank || literary.is_none() || science.is_none() {
        let body = if stream_blank && literary.is_none() && science.is_none() {
            "تُعبَّأ المعدلات والشعبة تلقائياً من النتائج الدراسية والقسم. إن لم تظهر، استخدم «تحديث من النتائج»."
        } else {
            "يحتاج التحليل إلى الشعبة الحالية ومعدل واحد على الأقل في كل مجموعة من المواد."
        };
        return Ok(result_json(
            false,
            None,
            stream.as_deref(),
            (literary, science),
            "neutral",
            "بانتظار الربط مع النتائج",
            body.to_string(),
        ));
    }

    let stream_str = stream.as_deref().unwrap_or_default();
    let lit = literary.unwrap_or_default();
    let sci = science.unwrap_or_default();
    let diff = sci - lit;

    if is_science_stream(stream_str) {
        return Ok(for_family(stream_str, lit, sci, diff, true));
    }
    if is_literary_stream(stream_str) {
        return Ok(for_family(stream_str, lit, sci, -diff, false));
    }

    Ok(result_json(
        true,
        Some(60.0),
        Some(stream_str),
        (Some(lit), Some(sci)),
        "ok",
        "تحليل عام للنتائج",
        format!(
            "معدل الأدبية: {} — معدل العلمية: {}. قارن النتائج مع متطلبات الشعبة المختارة.",
            format_f2(lit),
            format_f2(sci),
        ),
    ))
}
