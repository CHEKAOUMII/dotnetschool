//! The Rust port of `src/Pencil2.Application/ImportCenter/`.
//!
//! Replace each `unimplemented!` with the port of the source function. Return `Err` where
//! the source throws or raises: the caller gets an error there too. After changing a
//! signature, run `rust-anything refresh` to regenerate the bindings. `rust-anything diff` checks
//! behavior against what the source recorded.

#![forbid(unsafe_code)]

use std::collections::{HashMap, HashSet};
use std::sync::OnceLock;

use lazy_regex::regex;
use serde_json::{Map, Value, json};
use unicode_general_category::{GeneralCategory, get_general_category};
use unicode_normalization::UnicodeNormalization;

const CODE_ALIASES: &[&str] = &[
    "code",
    "studentcode",
    "massar",
    "massarcode",
    "codemassar",
    "codeeleve",
    "الرمز",
    "رمز",
    "رقم التلميذ",
    "cne",
];
const FAMILY_ALIASES: &[&str] = &[
    "familyname",
    "lastname",
    "nom",
    "النسب",
    "العائلي",
    "الاسم العائلي",
];
const FIRST_ALIASES: &[&str] = &["firstname", "name", "prenom", "الاسم", "الإسم", "الاسم الشخصي"];
const FULL_ALIASES: &[&str] = &[
    "fullname",
    "studentname",
    "nomcomplet",
    "الاسم الكامل",
    "الاسم والنسب",
];
const GENDER_ALIASES: &[&str] = &["gender", "sex", "genre", "النوع", "الجنس"];
const BIRTH_DATE_ALIASES: &[&str] = &[
    "birthdate",
    "dateofbirth",
    "datedenaissance",
    "تاريخ الازدياد",
    "تاريخ الميلاد",
];
const BIRTH_PLACE_ALIASES: &[&str] = &[
    "birthplace",
    "placeofbirth",
    "lieudenaissance",
    "مكان الازدياد",
    "مكان الميلاد",
    "مسقط الرأس",
];
const SECTION_ALIASES: &[&str] = &["القسم", "الفصل", "section", "class", "classe", "group"];
const LEVEL_ALIASES: &[&str] = &[
    "المستوى",
    "المستوى الدراسي",
    "level",
    "school level",
    "schoollevel",
    "niveau",
];
const SCHOOL_ALIASES: &[&str] = &[
    "المؤسسة",
    "اسم المؤسسة",
    "school",
    "school name",
    "institution",
    "établissement",
    "etablissement",
    "nom établissement",
];
const YEAR_ALIASES: &[&str] = &[
    "الموسم الدراسي",
    "السنة الدراسية",
    "السنة",
    "anné scolaire",
    "annee scolaire",
    "school year",
    "schoolyear",
];

const DEFAULT_COLUMNS: &[(&str, &[&str])] = &[
    ("code", CODE_ALIASES),
    ("familyName", FAMILY_ALIASES),
    ("firstName", FIRST_ALIASES),
    ("fullName", FULL_ALIASES),
    ("gender", GENDER_ALIASES),
    ("birthDate", BIRTH_DATE_ALIASES),
    ("birthPlace", BIRTH_PLACE_ALIASES),
    ("section", SECTION_ALIASES),
    ("level", LEVEL_ALIASES),
    ("schoolName", SCHOOL_ALIASES),
];

const DEFAULT_METADATA: &[(&str, &[&str])] = &[
    ("schoolName", SCHOOL_ALIASES),
    ("level", LEVEL_ALIASES),
    ("section", SECTION_ALIASES),
    ("schoolYear", YEAR_ALIASES),
];

const NON_QUALIFIANT: &[(&str, &str)] = &[
    ("1APIC", "الأولى إعدادي مسار دولي"),
    ("2APIC", "الثانية إعدادي مسار دولي"),
    ("3APIC", "الثالثة إعدادي مسار دولي"),
    ("1AC", "الأولى ثانوي إعدادي"),
    ("2AC", "الثانية ثانوي إعدادي"),
    ("3AC", "الثالثة ثانوي إعدادي"),
    ("1AP", "الأولى ابتدائي"),
    ("2AP", "الثانية ابتدائي"),
    ("3AP", "الثالثة ابتدائي"),
    ("4AP", "الرابعة ابتدائي"),
    ("5AP", "الخامسة ابتدائي"),
    ("6AP", "السادسة ابتدائي"),
];

const TEMPLATE_ID: &[u16] = &[
    109, 97, 115, 115, 97, 114, 95, 115, 116, 117, 100, 101, 110, 116, 115, 95, 115, 116, 97, 110,
    100, 97, 114, 100,
];
const TEMPLATE_DESCRIPTION: &[u16] = &[
    77, 97, 115, 115, 97, 114, 32, 115, 116, 97, 110, 100, 97, 114, 100, 32, 115, 116, 117, 100,
    101, 110, 116, 115, 32, 101, 120, 112, 111, 114, 116, 32, 40, 1604, 1575, 1574, 1581, 1577, 32,
    1578, 1604, 1575, 1605, 1610, 1584, 32, 1575, 1604, 1605, 1572, 1587, 1587, 1577, 41,
];
const SHEET_PATTERN_0: &[u16] = &[
    1604, 1575, 1574, 1581, 1577, 32, 1575, 1604, 1578, 1604, 1575, 1605, 1610, 1584,
];
const SHEET_PATTERN_1: &[u16] = &[46, 42];
const QUALIFIANT_LEVELS: &[(&str, &[u16])] = &[
    (
        "TCSF",
        &[
            1575, 1604, 1580, 1584, 1593, 32, 1575, 1604, 1605, 1588, 1578, 1585, 1603, 32, 1575,
            1604, 1593, 1604, 1605, 1610, 32, 1582, 1610, 1575, 1585, 32, 1601, 1585, 1606, 1587,
            1610, 1577,
        ],
    ),
    (
        "TCSA",
        &[
            1575, 1604, 1580, 1584, 1593, 32, 1575, 1604, 1605, 1588, 1578, 1585, 1603, 32, 1575,
            1604, 1593, 1604, 1605, 1610, 32, 1582, 1610, 1575, 1585, 32, 1593, 1585, 1576, 1610,
            1577,
        ],
    ),
    (
        "TCS",
        &[
            1575, 1604, 1580, 1584, 1593, 32, 1575, 1604, 1605, 1588, 1578, 1585, 1603, 32, 1575,
            1604, 1593, 1604, 1605, 1610,
        ],
    ),
    (
        "TCLSH",
        &[
            1575, 1604, 1580, 1584, 1593, 32, 1575, 1604, 1605, 1588, 1578, 1585, 1603, 32, 1604,
            1604, 1570, 1583, 1575, 1576, 32, 1608, 1575, 1604, 1593, 1604, 1608, 1605, 32, 1575,
            1604, 1573, 1606, 1587, 1575, 1606, 1610, 1577,
        ],
    ),
    (
        "TCL",
        &[
            1575, 1604, 1580, 1584, 1593, 32, 1575, 1604, 1605, 1588, 1578, 1585, 1603, 32, 1604,
            1604, 1570, 1583, 1575, 1576, 32, 1608, 1575, 1604, 1593, 1604, 1608, 1605, 32, 1575,
            1604, 1573, 1606, 1587, 1575, 1606, 1610, 1577,
        ],
    ),
    (
        "TCTF",
        &[
            1575, 1604, 1580, 1584, 1593, 32, 1575, 1604, 1605, 1588, 1578, 1585, 1603, 32, 1575,
            1604, 1578, 1603, 1606, 1608, 1604, 1608, 1580, 1610,
        ],
    ),
    (
        "1BACSMF",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1593, 1604, 1608, 1605, 32, 1585, 1610, 1575, 1590, 1610, 1577, 32, 1582,
            1610, 1575, 1585, 32, 1601, 1585, 1606, 1587, 1610, 1577,
        ],
    ),
    (
        "1BACSMA",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1593, 1604, 1608, 1605, 32, 1585, 1610, 1575, 1590, 1610, 1577, 32, 1582,
            1610, 1575, 1585, 32, 1593, 1585, 1576, 1610, 1577,
        ],
    ),
    (
        "1BACSM",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1575, 1604, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1585, 1610, 1575, 1590,
            1610, 1577,
        ],
    ),
    (
        "1BACSEF",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1593, 1604, 1608, 1605, 32, 1578, 1580, 1585, 1610, 1576, 1610, 1577, 32,
            1582, 1610, 1575, 1585, 32, 1601, 1585, 1606, 1587, 1610, 1577,
        ],
    ),
    (
        "1BACSEA",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1593, 1604, 1608, 1605, 32, 1578, 1580, 1585, 1610, 1576, 1610, 1577, 32,
            1582, 1610, 1575, 1585, 32, 1593, 1585, 1576, 1610, 1577,
        ],
    ),
    (
        "1BACSE",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1593, 1604, 1608, 1605, 32, 1578, 1580, 1585, 1610, 1576, 1610, 1577,
        ],
    ),
    (
        "1BACSH",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1570, 1583, 1575, 1576, 32, 1608, 1593, 1604, 1608, 1605, 32, 1573, 1606,
            1587, 1575, 1606, 1610, 1577,
        ],
    ),
    (
        "1BACL",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1570, 1583, 1575, 1576, 32, 1608, 1593, 1604, 1608, 1605, 32, 1573, 1606,
            1587, 1575, 1606, 1610, 1577,
        ],
    ),
    (
        "1BACSEG",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1573, 1602, 1578, 1589, 1575, 1583,
            32, 1608, 1575, 1604, 1578, 1583, 1576, 1610, 1585,
        ],
    ),
    (
        "1BACECO",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1573, 1602, 1578, 1589, 1575, 1583,
            32, 1608, 1575, 1604, 1578, 1583, 1576, 1610, 1585,
        ],
    ),
    (
        "1BACGE",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1573, 1602, 1578, 1589, 1575, 1583,
            32, 1608, 1575, 1604, 1578, 1583, 1576, 1610, 1585,
        ],
    ),
    (
        "2BACSMA",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1585, 1610, 1575, 1590, 1610, 1577, 32,
            1571,
        ],
    ),
    (
        "2BACSMB",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1585, 1610, 1575, 1590, 1610, 1577, 32,
            1576,
        ],
    ),
    (
        "2BACSM",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1585, 1610, 1575, 1590, 1610, 1577,
        ],
    ),
    (
        "2BACSVTF",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1581, 1610, 1575, 1577, 32,
            1608, 1575, 1604, 1571, 1585, 1590,
        ],
    ),
    (
        "2BACSVT",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1581, 1610, 1575, 1577, 32,
            1608, 1575, 1604, 1571, 1585, 1590,
        ],
    ),
    (
        "2BACPCF",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1601, 1610, 1586, 1610, 1575, 1574, 1610,
            1577, 32, 1582, 1610, 1575, 1585, 32, 1601, 1585, 1606, 1587, 1610, 1577,
        ],
    ),
    (
        "2BACPC",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1601, 1610, 1586, 1610, 1575, 1574, 1610,
            1577,
        ],
    ),
    (
        "2BACSPF",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1601, 1610, 1586, 1610, 1575, 1574, 1610,
            1577, 32, 1582, 1610, 1575, 1585, 32, 1601, 1585, 1606, 1587, 1610, 1577,
        ],
    ),
    (
        "2BACSP",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1601, 1610, 1586, 1610, 1575, 1574, 1610,
            1577,
        ],
    ),
    (
        "2BACSHF",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1570, 1583, 1575, 1576, 32, 1608, 1593, 1604, 1608, 1605, 32, 1573,
            1606, 1587, 1575, 1606, 1610, 1577,
        ],
    ),
    (
        "2BACSH",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1570, 1583, 1575, 1576, 32, 1608, 1593, 1604, 1608, 1605, 32, 1573,
            1606, 1587, 1575, 1606, 1610, 1577,
        ],
    ),
    (
        "2BACL",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1570, 1583, 1575, 1576, 32, 1608, 1593, 1604, 1608, 1605, 32, 1573,
            1606, 1587, 1575, 1606, 1610, 1577,
        ],
    ),
    (
        "2BACLETF",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1570, 1583, 1575, 1576,
        ],
    ),
    (
        "2BACLET",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1570, 1583, 1575, 1576,
        ],
    ),
    (
        "2BACSECF",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1573, 1602, 1578, 1589, 1575,
            1583, 32, 1608, 1575, 1604, 1578, 1583, 1576, 1610, 1585,
        ],
    ),
    (
        "2BACSEC",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1573, 1602, 1578, 1589, 1575,
            1583, 32, 1608, 1575, 1604, 1578, 1583, 1576, 1610, 1585,
        ],
    ),
    (
        "2BACSE",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1573, 1602, 1578, 1589, 1575,
            1583, 32, 1608, 1575, 1604, 1578, 1583, 1576, 1610, 1585,
        ],
    ),
    (
        "2BACECO",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1573, 1602, 1578, 1589, 1575,
            1583, 32, 1608, 1575, 1604, 1578, 1583, 1576, 1610, 1585,
        ],
    ),
    (
        "2BACSGCF",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1578, 1583, 1576, 1610, 1585,
            32, 1575, 1604, 1605, 1581, 1575, 1587, 1576, 1575, 1578, 1610,
        ],
    ),
    (
        "2BACSGC",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1578, 1583, 1576, 1610, 1585,
            32, 1575, 1604, 1605, 1581, 1575, 1587, 1576, 1575, 1578, 1610,
        ],
    ),
    (
        "2BACGC",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1575, 1604, 1578, 1583, 1576, 1610, 1585,
            32, 1575, 1604, 1605, 1581, 1575, 1587, 1576, 1575, 1578, 1610,
        ],
    ),
    (
        "2BACSA",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1593, 1604, 1608, 1605, 32, 1588, 1585, 1593, 1610, 1577,
        ],
    ),
    (
        "2BACOAF",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1578, 1593, 1604, 1610, 1605, 32, 1571, 1589, 1610, 1604,
        ],
    ),
    (
        "2BACAO",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575, 32, 1578, 1593, 1604, 1610, 1605, 32, 1571, 1589, 1610, 1604,
        ],
    ),
];
const COARSE_LEVELS: &[(&str, &str, &[u16])] = &[
    (
        "TC",
        "tc",
        &[
            1575, 1604, 1580, 1584, 1593, 32, 1575, 1604, 1605, 1588, 1578, 1585, 1603,
        ],
    ),
    (
        "1BAC",
        "1bac",
        &[
            1575, 1604, 1571, 1608, 1604, 1609, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585, 1610,
            1575,
        ],
    ),
    (
        "2BAC",
        "2bac",
        &[
            1575, 1604, 1579, 1575, 1606, 1610, 1577, 32, 1576, 1575, 1603, 1575, 1604, 1608, 1585,
            1610, 1575,
        ],
    ),
];
const EMPTY_LEVEL_NAME: &[u16] = &[1571, 1582, 1585, 1609];

const VALID_STATUS: &[&str] = &[
    "active",
    "dropout",
    "expelled",
    "not_enrolled", // recorded-literal: Pencil2.Domain StudentStatusCodes.NotEnrolled
    "transferred_in", // recorded-literal: Pencil2.Domain StudentStatusCodes.TransferredIn
];

fn nre() -> String {
    "System.NullReferenceException: Object reference not set to an instance of an object."
        .to_string()
}

fn is_bidi_mark(c: char) -> bool {
    matches!(c, '\u{200E}' | '\u{200F}' | '\u{202A}'..='\u{202E}')
}

fn is_mn(c: char) -> bool {
    get_general_category(c) == GeneralCategory::NonspacingMark
}

fn is_haraka_or_tatweel(c: char) -> bool {
    ('\u{064B}'..='\u{065F}').contains(&c) || c == '\u{0670}' || c == '\u{0640}'
}

fn is_key_char(c: char) -> bool {
    c.is_ascii_lowercase() || c.is_ascii_digit() || ('\u{0600}'..='\u{06FF}').contains(&c)
}

fn is_quote(c: char) -> bool {
    matches!(c, '«' | '»' | '\u{201C}' | '\u{201D}' | '"' | '\'' | '`')
}

fn is_school_punct(c: char) -> bool {
    matches!(
        c,
        '(' | ')'
            | '['
            | ']'
            | '{'
            | '}'
            | '.'
            | ','
            | '\u{060C}'
            | ':'
            | '\u{061B}'
            | ';'
            | '|'
            | '/'
            | '\\'
            | '_'
            | '-'
    )
}

fn latin_digit(c: char) -> char {
    let u = u32::from(c);
    if (0x0660..=0x0669).contains(&u) {
        char::from(b'0' + (u - 0x0660) as u8)
    } else if (0x06F0..=0x06F9).contains(&u) {
        char::from(b'0' + (u - 0x06F0) as u8)
    } else {
        c
    }
}

fn push_lower_invariant(c: char, out: &mut String) {
    // .NET invariant lowercase leaves U+0130 in place. Rust expands it to i + dot.
    if c == '\u{0130}' {
        out.push(c);
        return;
    }
    let mut chars = c.to_lowercase();
    let Some(first) = chars.next() else {
        out.push(c);
        return;
    };
    if chars.next().is_some() {
        out.push(c);
    } else {
        out.push(first);
    }
}

fn push_upper_invariant(c: char, out: &mut String) {
    let mut chars = c.to_uppercase();
    let Some(first) = chars.next() else {
        out.push(c);
        return;
    };
    out.push(first);
    for ch in chars {
        out.push(ch);
    }
}

fn map_case(value: &str, upper: bool) -> String {
    let mut out = String::with_capacity(value.len());
    for c in value.chars() {
        if upper {
            push_upper_invariant(c, &mut out);
        } else {
            push_lower_invariant(c, &mut out);
        }
    }
    out
}

fn lower_invariant(value: &str) -> String {
    map_case(value, false)
}

fn upper_invariant(value: &str) -> String {
    map_case(value, true)
}

fn collapse_ws(value: &str) -> String {
    regex!(r"\s+").replace_all(value, " ").into_owned()
}

fn text_str(value: &str) -> String {
    let stripped: String = value.chars().filter(|c| !is_bidi_mark(*c)).collect();
    collapse_ws(&stripped).trim().to_string()
}

fn text_opt(value: Option<&str>) -> String {
    value.map(text_str).unwrap_or_default()
}

fn is_null_or_white(value: Option<&str>) -> bool {
    value.is_none_or(|text| text.chars().all(char::is_whitespace))
}

fn fold_letter(c: char) -> char {
    match c {
        '\u{0623}' | '\u{0625}' | '\u{0622}' | '\u{0671}' => '\u{0627}',
        '\u{0624}' => '\u{0648}',
        '\u{0626}' | '\u{0649}' => '\u{064A}',
        '\u{0629}' => '\u{0647}',
        other => other,
    }
}

fn fold_chars(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    for c in value.nfd() {
        if is_mn(c) || is_haraka_or_tatweel(c) {
            continue;
        }
        out.push(fold_letter(c));
    }
    out
}

fn utf16_len(value: &str) -> i64 {
    i64::try_from(value.encode_utf16().count()).unwrap_or(i64::MAX)
}

fn to_latin_digits_str(value: Option<&str>) -> String {
    let text = text_opt(value);
    if text.is_empty() {
        return String::new();
    }
    text.chars().map(latin_digit).collect()
}

/// `NormalizeKey` keeps Arabic-Indic digits. Only `ToLatinDigits` / `FoldArabic` rewrite them.
fn normalize_key_str(value: Option<&str>) -> String {
    let raw = text_opt(value);
    if raw.is_empty() {
        return String::new();
    }
    let folded = lower_invariant(&fold_chars(&raw));
    folded.chars().filter(|c| is_key_char(*c)).collect()
}

fn fold_arabic_str(value: Option<&str>) -> String {
    let mut raw = to_latin_digits_str(value);
    if raw.is_empty() {
        return String::new();
    }
    raw = raw.replace(['\u{00A0}', '\u{202F}'], " ");
    fold_chars(collapse_ws(&raw).trim())
}

fn replace_school_punct(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    let mut in_run = false;
    for c in value.chars() {
        if is_school_punct(c) {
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

fn normalize_school_name_str(value: Option<&str>) -> String {
    let lower = lower_invariant(&fold_arabic_str(value));
    let unquoted: String = lower.chars().filter(|c| !is_quote(*c)).collect();
    collapse_ws(&replace_school_punct(&unquoted))
        .trim()
        .to_string()
}

fn normalize_school_year_str(value: Option<&str>) -> Option<String> {
    if is_null_or_white(value) {
        return None;
    }
    let latin = to_latin_digits_str(value);
    let caps = regex!(r"\b(20\d{2})\s*[/\-_]\s*(20\d{2})\b").captures(&latin)?;
    let y1 = caps.get(1)?.as_str().parse::<i32>().ok()?;
    let y2 = caps.get(2)?.as_str().parse::<i32>().ok()?;
    if y2 == y1 + 1 {
        Some(format!("{y1}/{y2}"))
    } else {
        None
    }
}

/// Excel-looking numeric text only. A trailing `.0` run is removed after Latin digits.
fn normalize_student_code(value: Option<&str>) -> String {
    let mut raw = to_latin_digits_str(value);
    raw = raw.trim_start_matches('\'').to_string();
    raw = regex!(r"\s+").replace_all(&raw, "").into_owned();
    if raw.is_empty() {
        return String::new();
    }
    if regex!(r"^\d+\.0+$").is_match(&raw) {
        raw = regex!(r"\.0+$").replace(&raw, "").into_owned();
    }
    upper_invariant(&raw)
}

fn alias_score_str(value: Option<&str>, aliases: &[String]) -> i64 {
    let key = normalize_key_str(value);
    if key.is_empty() {
        return 0;
    }
    let mut best = 0i64;
    for alias in aliases {
        let alias_key = normalize_key_str(Some(alias));
        if alias_key.is_empty() {
            continue;
        }
        let len = utf16_len(&alias_key);
        if key == alias_key {
            best = best.max(1000 + len);
        } else if key.contains(&alias_key) {
            best = best.max(len);
        }
    }
    best
}

fn is_only_alias_str(value: Option<&str>, aliases: &[String]) -> bool {
    let key = regex!(r"[:：]+$")
        .replace(&normalize_key_str(value), "")
        .into_owned();
    aliases
        .iter()
        .any(|alias| key == normalize_key_str(Some(alias)))
}

fn owned_aliases(aliases: &[&str]) -> Vec<String> {
    aliases.iter().map(|alias| (*alias).to_string()).collect()
}

fn owned_pairs(table: &[(&str, &[&str])]) -> Vec<(String, Vec<String>)> {
    table
        .iter()
        .map(|(role, aliases)| ((*role).to_string(), owned_aliases(aliases)))
        .collect()
}

fn template_dict(template: &Value, key: &str) -> Vec<(String, Vec<String>)> {
    let Some(obj) = template.get(key).and_then(Value::as_object) else {
        return Vec::new();
    };
    obj.iter()
        .map(|(name, value)| {
            let aliases = value
                .as_array()
                .map(|items| {
                    items
                        .iter()
                        .filter_map(|item| item.as_str().map(str::to_string))
                        .collect()
                })
                .unwrap_or_default();
            (name.clone(), aliases)
        })
        .collect()
}

fn column_pairs(template: &Value) -> Vec<(String, Vec<String>)> {
    let parsed = template_dict(template, "Columns");
    if parsed.is_empty() {
        owned_pairs(DEFAULT_COLUMNS)
    } else {
        parsed
    }
}

fn metadata_pairs(template: &Value) -> Vec<(String, Vec<String>)> {
    let parsed = template_dict(template, "Metadata");
    if parsed.is_empty() {
        owned_pairs(DEFAULT_METADATA)
    } else {
        parsed
    }
}

fn lookup<'a>(pairs: &'a [(String, Vec<String>)], key: &str) -> &'a [String] {
    pairs
        .iter()
        .find(|(name, _)| name == key)
        .map(|(_, aliases)| aliases.as_slice())
        .unwrap_or(&[])
}

fn template_i64(template: &Value, key: &str, default: i64) -> i64 {
    template.get(key).and_then(Value::as_i64).unwrap_or(default)
}

fn template_strings(template: &Value, key: &str) -> Vec<String> {
    template
        .get(key)
        .and_then(Value::as_array)
        .map(|items| {
            items
                .iter()
                .filter_map(|item| item.as_str().map(str::to_string))
                .collect()
        })
        .unwrap_or_default()
}

fn nonneg_limit(len: usize, max: i64) -> usize {
    if max <= 0 {
        0
    } else {
        len.min(usize::try_from(max).unwrap_or(usize::MAX))
    }
}

fn header_index(row: &[Option<String>], aliases: &[String]) -> i64 {
    let mut best_index = -1i64;
    let mut best_score = 0i64;
    for (index, cell) in row.iter().enumerate() {
        let score = alias_score_str(cell.as_deref(), aliases);
        if score > best_score {
            best_score = score;
            best_index = i64::try_from(index).unwrap_or(i64::MAX);
        }
    }
    best_index
}

fn cells_from_value(value: &Value) -> Vec<Option<String>> {
    let Some(items) = value.as_array() else {
        return Vec::new();
    };
    items
        .iter()
        .map(|item| match item {
            Value::String(text) => Some(text.clone()),
            _ => None,
        })
        .collect()
}

fn cells_to_json(cells: &[Option<String>]) -> Value {
    Value::Array(
        cells
            .iter()
            .map(|cell| match cell {
                Some(text) => Value::String(text.clone()),
                None => Value::Null,
            })
            .collect(),
    )
}

fn split_colon(value: &str) -> Option<(&str, &str)> {
    let (index, ch) = value
        .char_indices()
        .find(|(_, c)| *c == ':' || *c == '：')?;
    Some((&value[..index], &value[index + ch.len_utf8()..]))
}

fn read_inline_str(value: Option<&str>, aliases: &[String]) -> String {
    let raw = text_opt(value);
    let Some((prefix, suffix)) = split_colon(&raw) else {
        return String::new();
    };
    if alias_score_str(Some(prefix), aliases) == 0 {
        return String::new();
    }
    text_str(suffix)
}

fn is_separator_only(value: &str) -> bool {
    regex!(r"^[:：—\-]+$").is_match(value)
}

fn row_cells(row: &Value) -> Result<Vec<Option<String>>, String> {
    if row.is_null() {
        return Err(nre());
    }
    Ok(cells_from_value(row))
}

fn read_labeled_str(rows: &[Value], aliases: &[String], row_limit: i64) -> Result<String, String> {
    let limit = nonneg_limit(rows.len(), row_limit);
    for row_index in 0..limit {
        let row = if rows[row_index].is_null() {
            Vec::new()
        } else {
            cells_from_value(&rows[row_index])
        };
        for (col, cell) in row.iter().enumerate() {
            let raw = text_opt(cell.as_deref());
            if raw.is_empty() || alias_score_str(Some(&raw), aliases) == 0 {
                continue;
            }
            let inline = read_inline_str(Some(&raw), aliases);
            if !inline.is_empty() {
                return Ok(inline);
            }
            if !is_only_alias_str(Some(&raw), aliases) {
                continue;
            }
            for offset in [1_i64, -1, 2, -2, 3, -3, 4, -4] {
                let target = i64::try_from(col).unwrap_or(i64::MAX) + offset;
                if target < 0 {
                    continue;
                }
                let Some(target) = usize::try_from(target).ok() else {
                    continue;
                };
                if target >= row.len() {
                    continue;
                }
                let candidate = text_opt(row[target].as_deref());
                if !candidate.is_empty()
                    && alias_score_str(Some(&candidate), aliases) == 0
                    && !is_separator_only(&candidate)
                {
                    return Ok(candidate);
                }
            }
            for row_offset in 1..=2 {
                let target_row = row_index + row_offset;
                if target_row >= rows.len() {
                    continue;
                }
                let below = row_cells(&rows[target_row])?;
                if col >= below.len() {
                    continue;
                }
                let candidate = text_opt(below[col].as_deref());
                if !candidate.is_empty()
                    && alias_score_str(Some(&candidate), aliases) == 0
                    && !is_separator_only(&candidate)
                {
                    return Ok(candidate);
                }
            }
        }
    }
    Ok(String::new())
}

fn is_composed(role: &str) -> bool {
    role == "familyName" || role == "firstName"
}

fn map_headers(headers: &[Option<String>], template: &Value) -> Value {
    let columns = column_pairs(template);
    let roles: Vec<String> = columns.iter().map(|(role, _)| role.clone()).collect();
    let mut candidates = Vec::new();
    for (role_order, (role, aliases)) in columns.iter().enumerate() {
        for (index, cell) in headers.iter().enumerate() {
            let score = alias_score_str(cell.as_deref(), aliases);
            if score > 0 {
                candidates.push((role.clone(), index, score, role_order));
            }
        }
    }
    candidates.sort_by(|left, right| {
        right
            .2
            .cmp(&left.2)
            .then(left.1.cmp(&right.1))
            .then(left.3.cmp(&right.3))
    });

    let mut assigned: HashMap<String, i64> = roles.iter().map(|role| (role.clone(), -1)).collect();
    let mut column_owner: HashMap<usize, String> = HashMap::new();
    let mut blocked = Vec::new();
    let mut seen_block = HashSet::new();
    for (role, index, _, _) in candidates {
        if assigned.get(&role).copied().unwrap_or(-1) != -1 {
            continue;
        }
        if let Some(owner) = column_owner.get(&index) {
            if seen_block.insert(role.clone()) {
                blocked.push((role, owner.clone(), index));
            }
            continue;
        }
        assigned.insert(role.clone(), i64::try_from(index).unwrap_or(i64::MAX));
        column_owner.insert(index, role);
    }

    let mut positions = Map::new();
    for role in &roles {
        positions.insert(
            role.clone(),
            json!(assigned.get(role).copied().unwrap_or(-1)),
        );
    }
    let mut collisions = Vec::new();
    for (role, owner, index) in blocked {
        if assigned.get(&role).copied().unwrap_or(-1) == -1
            && is_composed(&role)
            && is_composed(&owner)
        {
            collisions.push(json!([role, owner, index]));
        }
    }
    let mut missing = Vec::new();
    for required in template_strings(template, "RequiredColumns") {
        let idx = assigned.get(&required).copied();
        if idx.is_none_or(|value| value == -1) {
            missing.push(Value::String(required));
        }
    }
    json!({
        "HeaderRowIndex": -1,
        "ColumnPositions": Value::Object(positions),
        "MissingRequiredColumns": missing,
        "Collisions": collisions,
    })
}

fn strip_trailing_section(value: &str) -> String {
    regex!(r"[-_\s]?\d+$").replace(value, "").trim().to_string()
}

fn decode_units(units: &[u16]) -> String {
    String::from_utf16(units).unwrap_or_default()
}

fn qual_order() -> &'static [usize] {
    static ORDER: OnceLock<Vec<usize>> = OnceLock::new();
    ORDER
        .get_or_init(|| {
            let mut order: Vec<usize> = (0..QUALIFIANT_LEVELS.len()).collect();
            order.sort_by_key(|index| std::cmp::Reverse(QUALIFIANT_LEVELS[*index].0.len()));
            order
        })
        .as_slice()
}

fn match_level(section: &str) -> (String, String) {
    if section.is_empty() {
        return ("other".to_string(), decode_units(EMPTY_LEVEL_NAME));
    }
    let upper = strip_trailing_section(&upper_invariant(section.trim()));
    for index in qual_order() {
        let (code, name) = QUALIFIANT_LEVELS[*index];
        if upper == code || upper.starts_with(code) {
            return (code.to_ascii_lowercase(), decode_units(name));
        }
    }
    for (prefix, code, name) in COARSE_LEVELS {
        if upper.starts_with(prefix) {
            return ((*code).to_string(), decode_units(name));
        }
    }
    ("other".to_string(), section.to_string())
}

fn normalize_level_str(value: Option<&str>) -> String {
    let raw = to_latin_digits_str(value);
    if is_null_or_white(Some(&raw)) {
        return String::new();
    }
    let upper = strip_trailing_section(&upper_invariant(raw.trim()));
    for (code, name) in NON_QUALIFIANT {
        if upper == *code || upper.starts_with(code) {
            return (*name).to_string();
        }
    }
    let (mut code, mut name) = match_level(&raw);
    if matches!(code.as_str(), "tc" | "1bac" | "2bac" | "other") {
        let compact = regex!(r"[\s\-_]+").replace_all(&upper, "").into_owned();
        if compact != upper {
            let (compact_code, compact_name) = match_level(&compact);
            if compact_code != "other" {
                code = compact_code;
                name = compact_name;
            }
        }
    }
    if code == "other" {
        raw.trim().to_string()
    } else {
        name
    }
}

fn canonical_cycle(cycle_code: Option<&str>) -> String {
    let Some(cycle_code) = cycle_code else {
        return String::new();
    };
    match lower_invariant(cycle_code.trim()).as_str() {
        "collegial" => "secondary_collegial".to_string(),
        "qualifiant" => "secondary_qualifiant".to_string(),
        other => other.to_string(),
    }
}

fn normalize_status_str(value: Option<&str>) -> Option<String> {
    let key = normalize_key_str(value);
    if key.is_empty() {
        return None;
    }
    let mapped = match key.as_str() {
        "active" | "متمدرس" | "نشيط" | "مستمر" | "مسجل" => "active",
        "dropout" | "منقطع" | "انقطاع" => "dropout",
        "expelled" | "مفصول" | "فصل" | "مطرود" | "طرد" => "expelled",
        "notenrolled" | "غيرملتحق" | "عدمالتحاق" | "لميلتحق" => {
            "not_enrolled"
        }
        "transferredin" | "وافد" | "تحويل" | "انتقال" => "transferred_in",
        other => {
            if VALID_STATUS.contains(&other) {
                return Some(other.to_string());
            }
            return None;
        }
    };
    Some(mapped.to_string())
}

fn aliases_value(table: &[(&str, &[&str])]) -> Value {
    let mut map = Map::new();
    for (role, aliases) in table {
        map.insert(
            (*role).to_string(),
            Value::Array(
                aliases
                    .iter()
                    .map(|alias| Value::String((*alias).to_string()))
                    .collect(),
            ),
        );
    }
    Value::Object(map)
}

fn student_template() -> Value {
    json!({
        "Id": decode_units(TEMPLATE_ID),
        "Kind": "MassarStudents",
        "Description": decode_units(TEMPLATE_DESCRIPTION),
        "SheetPatterns": [decode_units(SHEET_PATTERN_0), decode_units(SHEET_PATTERN_1)],
        "MaxHeaderScanRows": 60,
        "Metadata": aliases_value(DEFAULT_METADATA),
        "Columns": aliases_value(DEFAULT_COLUMNS),
        "RequiredColumns": ["code"],
    })
}

fn push_unique(out: &mut Vec<String>, seen: &mut HashSet<String>, value: String) {
    if value.is_empty() {
        return;
    }
    if seen.insert(value.clone()) {
        out.push(value);
    }
}

fn row_field(row: &Value, key: &str) -> Result<Option<String>, String> {
    if row.is_null() {
        return Err(nre());
    }
    let Some(values) = row.get("Values") else {
        return Err(nre());
    };
    if values.is_null() {
        return Err(nre());
    }
    let Some(values) = values.as_object() else {
        return Err(nre());
    };
    Ok(match values.get(key) {
        Some(Value::String(text)) => Some(text.clone()),
        _ => None,
    })
}

/// Port of `ExtractCoverage` (`src/Pencil2.Application/ImportCenter/DepartedStudentsDetector.cs:13`).
pub fn extract_coverage(
    file_rows: Option<Vec<serde_json::Value>>,
) -> Result<serde_json::Value, String> {
    let Some(file_rows) = file_rows else {
        return Err(nre());
    };
    let mut codes = Vec::new();
    let mut code_seen = HashSet::new();
    let mut sections = Vec::new();
    let mut section_seen = HashSet::new();
    for row in &file_rows {
        push_unique(
            &mut codes,
            &mut code_seen,
            normalize_student_code(row_field(row, "code")?.as_deref()),
        );
        push_unique(
            &mut sections,
            &mut section_seen,
            normalize_key_str(row_field(row, "section")?.as_deref()),
        );
    }
    Ok(json!({
        "FileCodes": codes,
        "CoveredSections": sections,
    }))
}

/// Port of `MessageKey` (`src/Pencil2.Application/ImportCenter/ImportErrorCodes.cs:105`).
pub fn message_key(code: String) -> Result<String, String> {
    Ok(format!("Import_Error_{code}"))
}

/// Port of `ToLatinDigits` (`src/Pencil2.Application/ImportCenter/ImportNormalizer.cs:30`).
pub fn to_latin_digits(value: Option<String>) -> Result<String, String> {
    Ok(to_latin_digits_str(value.as_deref()))
}

/// Port of `NormalizeKey` (`src/Pencil2.Application/ImportCenter/ImportNormalizer.cs:51`).
pub fn normalize_key(value: Option<String>) -> Result<String, String> {
    Ok(normalize_key_str(value.as_deref()))
}

/// Port of `FoldArabic` (`src/Pencil2.Application/ImportCenter/ImportNormalizer.cs:84`).
pub fn fold_arabic(value: Option<String>) -> Result<String, String> {
    Ok(fold_arabic_str(value.as_deref()))
}

/// Port of `NormalizeSchoolName` (`src/Pencil2.Application/ImportCenter/ImportNormalizer.cs:112`).
pub fn normalize_school_name(value: Option<String>) -> Result<String, String> {
    Ok(normalize_school_name_str(value.as_deref()))
}

/// Port of `NormalizeSchoolYear` (`src/Pencil2.Application/ImportCenter/ImportNormalizer.cs:139`).
pub fn normalize_school_year(value: Option<String>) -> Result<Option<String>, String> {
    Ok(normalize_school_year_str(value.as_deref()))
}

/// Port of `CycleLabelAr` (`src/Pencil2.Application/ImportCenter/ImportPreflight.cs:683`).
pub fn cycle_label_ar(cycle_code: Option<String>) -> Result<String, String> {
    let canon = canonical_cycle(cycle_code.as_deref());
    let label = match canon.as_str() {
        "secondary_collegial" => "الثانوي الإعدادي",
        "secondary_qualifiant" => "الثانوي التأهيلي",
        "primary" => "الابتدائي",
        _ => {
            return Ok(cycle_code.as_deref().unwrap_or("").trim().to_string());
        }
    };
    Ok(label.to_string())
}

/// Port of `DetectCycleFromLevelLabel` (`src/Pencil2.Application/ImportCenter/ImportPreflight.cs:712`).
pub fn detect_cycle_from_level_label(
    level_label: Option<String>,
) -> Result<Option<String>, String> {
    if is_null_or_white(level_label.as_deref()) {
        return Ok(None);
    }
    let key = normalize_key_str(level_label.as_deref());
    let cycle = if key.contains("اعدادي")
        || key.contains("apic")
        || key.contains("1ac")
        || key.contains("2ac")
        || key.contains("3ac")
    {
        "secondary_collegial"
    } else if key.contains("تاهيلي")
        || key.contains("باكالوريا")
        || key.contains("bac")
        || key.contains("جذع")
        || key.contains("tc")
    {
        "secondary_qualifiant"
    } else if key.contains("ابتدائي") || key.contains("ابتدايي") || key.contains("primary")
    {
        "primary"
    } else {
        return Ok(None);
    };
    Ok(Some(cycle.to_string()))
}

/// Port of `GetStudentTemplate` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:129`).
pub fn get_student_template() -> Result<serde_json::Value, String> {
    Ok(student_template())
}

/// Port of `AliasScore` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:153`).
pub fn alias_score(value: Option<String>, aliases: Vec<String>) -> Result<i64, String> {
    Ok(alias_score_str(value.as_deref(), &aliases))
}

/// Port of `MatchesAlias` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:183`).
pub fn matches_alias(value: Option<String>, aliases: Vec<String>) -> Result<bool, String> {
    Ok(alias_score_str(value.as_deref(), &aliases) > 0)
}

/// Port of `IsOnlyAlias` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:186`).
pub fn is_only_alias(value: Option<String>, aliases: Vec<String>) -> Result<bool, String> {
    Ok(is_only_alias_str(value.as_deref(), &aliases))
}

/// Port of `FindHeaderIndex` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:192`).
pub fn find_header_index(row: Vec<Option<String>>, aliases: Vec<String>) -> Result<i64, String> {
    Ok(header_index(&row, &aliases))
}

/// Port of `FindHeaderRow` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:208`).
///
/// `max_scan_rows` defaults to `MaxHeaderScanRowsDefault` in the source.
pub fn find_header_row(
    rows: Option<Vec<serde_json::Value>>,
    max_scan_rows: Option<i64>,
) -> Result<serde_json::Value, String> {
    let Some(rows) = rows else {
        return Err(nre());
    };
    let limit = nonneg_limit(rows.len(), max_scan_rows.unwrap_or(60));
    let code = owned_aliases(CODE_ALIASES);
    let full_name = owned_aliases(FULL_ALIASES);
    let first_name = owned_aliases(FIRST_ALIASES);
    let mut best_index = -1i64;
    let mut best_score = -1i64;
    let mut best_headers = Vec::new();
    for (index, row) in rows.iter().enumerate().take(limit) {
        let cells = if row.is_null() {
            Vec::new()
        } else {
            cells_from_value(row)
        };
        if header_index(&cells, &code) == -1 {
            continue;
        }
        let has_name =
            header_index(&cells, &full_name) != -1 || header_index(&cells, &first_name) != -1;
        let score = 1 + i64::from(has_name);
        if score > best_score {
            best_score = score;
            best_index = i64::try_from(index).unwrap_or(i64::MAX);
            best_headers = cells;
        }
    }
    Ok(json!([best_index, cells_to_json(&best_headers)]))
}

/// Port of `MapHeaderPositions` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:244`).
pub fn map_header_positions(
    headers: Vec<Option<String>>,
    template: serde_json::Value,
) -> Result<serde_json::Value, String> {
    if template.is_null() {
        return Err(nre());
    }
    Ok(map_headers(&headers, &template))
}

/// Port of `ReadInlineValue` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:326`).
pub fn read_inline_value(value: Option<String>, aliases: Vec<String>) -> Result<String, String> {
    Ok(read_inline_str(value.as_deref(), &aliases))
}

/// Port of `ReadLabeledValue` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:344`).
pub fn read_labeled_value(
    rows: Option<Vec<serde_json::Value>>,
    aliases: Vec<String>,
    row_limit: i64,
) -> Result<String, String> {
    let Some(rows) = rows else {
        return Err(nre());
    };
    read_labeled_str(&rows, &aliases, row_limit)
}

/// Port of `ExtractMetadata` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:412`).
pub fn extract_metadata(
    rows: Option<Vec<serde_json::Value>>,
    header_index: i64,
    template: serde_json::Value,
) -> Result<serde_json::Value, String> {
    let Some(rows) = rows else {
        return Err(nre());
    };
    if template.is_null() {
        return Err(nre());
    }
    let limit = if header_index == -1 {
        nonneg_limit(rows.len(), template_i64(&template, "MaxHeaderScanRows", 60))
    } else {
        nonneg_limit(rows.len(), header_index)
    };
    let metadata = metadata_pairs(&template);
    let limit = i64::try_from(limit).unwrap_or(i64::MAX);
    let school_name = read_labeled_str(&rows, lookup(&metadata, "schoolName"), limit)?;
    let level = read_labeled_str(&rows, lookup(&metadata, "level"), limit)?;
    let section = read_labeled_str(&rows, lookup(&metadata, "section"), limit)?;
    let school_year = read_labeled_str(&rows, lookup(&metadata, "schoolYear"), limit)?;
    Ok(json!({
        "SchoolName": school_name,
        "Level": level,
        "Section": section,
        "SchoolYear": school_year,
        "Extra": {},
    }))
}

/// Port of `NormalizeLevel` (`src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs:428`).
pub fn normalize_level(value: Option<String>) -> Result<String, String> {
    Ok(normalize_level_str(value.as_deref()))
}

/// Port of `NormalizeStatus` (`src/Pencil2.Application/ImportCenter/StudentStatusValidator.cs:10`).
pub fn normalize_status(value: Option<String>) -> Result<Option<String>, String> {
    Ok(normalize_status_str(value.as_deref()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn latin_digits_and_keys_keep_distinct_digit_policies() {
        assert_eq!(
            to_latin_digits(Some("٠١٢۳".to_string())),
            Ok("0123".to_string())
        );
        assert_eq!(
            normalize_key(Some("١٢٣".to_string())),
            Ok("١٢٣".to_string())
        );
        assert_eq!(fold_arabic(Some("١٢٣".to_string())), Ok("123".to_string()));
        assert_eq!(
            normalize_key(Some("مَـدرسة".to_string())),
            Ok("مدرسه".to_string())
        );
        assert_eq!(
            normalize_key(Some("الإسم".to_string())),
            Ok("الاسم".to_string())
        );
        assert_eq!(
            normalize_key(Some("مؤسسة".to_string())),
            Ok("موسسه".to_string())
        );
    }

    #[test]
    fn school_year_uses_only_the_first_pair() {
        assert_eq!(
            normalize_school_year(Some("٢٠٢٤ / ٢٠٢٥".to_string())),
            Ok(Some("2024/2025".to_string()))
        );
        assert_eq!(
            normalize_school_year(Some("2024/2026/2027".to_string())),
            Ok(None)
        );
        assert_eq!(
            normalize_school_year(Some("x2024/2025".to_string())),
            Ok(None)
        );
        assert_eq!(normalize_school_year(Some("   ".to_string())), Ok(None));
    }

    #[test]
    fn cycle_and_status_aliases() {
        assert_eq!(
            cycle_label_ar(Some("  Collegial ".to_string())),
            Ok("الثانوي الإعدادي".to_string())
        );
        assert_eq!(
            cycle_label_ar(Some("  Foo ".to_string())),
            Ok("Foo".to_string())
        );
        assert_eq!(
            detect_cycle_from_level_label(Some("1AC".to_string())),
            Ok(Some("secondary_collegial".to_string()))
        );
        assert_eq!(
            detect_cycle_from_level_label(Some("١AC".to_string())),
            Ok(None)
        );
        assert_eq!(
            detect_cycle_from_level_label(Some("21AC".to_string())),
            Ok(Some("secondary_collegial".to_string()))
        );
        assert_eq!(
            detect_cycle_from_level_label(Some("stc".to_string())),
            Ok(Some("secondary_qualifiant".to_string()))
        );
        assert_eq!(
            normalize_status(Some("غير ملتحق".to_string())),
            Ok(Some("not_enrolled".to_string()))
        );
        assert_eq!(
            normalize_status(Some("not_enrolled".to_string())),
            Ok(Some("not_enrolled".to_string()))
        );
        assert_eq!(normalize_status(Some("inactive".to_string())), Ok(None));
    }

    #[test]
    fn levels_strip_section_numbers_and_compact_separators() {
        assert_eq!(
            normalize_level(Some("1APIC-2".to_string())),
            Ok("الأولى إعدادي مسار دولي".to_string())
        );
        assert_eq!(
            normalize_level(Some("١AP".to_string())),
            Ok("الأولى ابتدائي".to_string())
        );
        assert_ne!(
            normalize_level(Some("2BAC PC".to_string())),
            Ok("2BAC PC".to_string())
        );
        assert_eq!(
            normalize_level(Some("مستوى حر".to_string())),
            Ok("مستوى حر".to_string())
        );
    }

    #[test]
    fn coverage_normalizes_excel_text_and_keeps_first_seen_order() {
        let rows = vec![
            json!({"RowNumber": 2, "Values": {"code": "'g12345", "section": "1APIC-1"}}),
            json!({"RowNumber": 3, "Values": {"code": "G12345", "section": "١APIC-1"}}),
            json!({"RowNumber": 4, "Values": {"code": "١٢٣٤٥.٠", "section": ""}}),
            json!({"RowNumber": 5, "Values": {"code": "67890.00", "section": "القسم 1"}}),
            json!({"RowNumber": 6, "Values": {"code": "12345.50", "section": "القسم 1"}}),
        ];
        assert_eq!(
            extract_coverage(Some(rows)),
            Ok(json!({
                "FileCodes": ["G12345", "12345", "67890", "12345.50"],
                "CoveredSections": ["1apic1", "١apic1", "القسم1"],
            }))
        );
    }

    #[test]
    fn header_collision_keeps_family_name_over_contained_first_name() {
        let binding = map_header_positions(
            vec![Some("الاسم العائلي".to_string()), Some("الجنس".to_string())],
            json!({
                "Columns": {},
                "RequiredColumns": ["code", "status"],
            }),
        );
        assert!(binding.is_ok());
        let Some(binding) = binding.ok() else {
            return;
        };
        assert_eq!(
            binding
                .get("ColumnPositions")
                .and_then(|positions| positions.get("familyName"))
                .and_then(Value::as_i64),
            Some(0)
        );
        assert_eq!(
            binding
                .get("ColumnPositions")
                .and_then(|positions| positions.get("firstName"))
                .and_then(Value::as_i64),
            Some(-1)
        );
        assert_eq!(
            binding.get("Collisions"),
            Some(&json!([["firstName", "familyName", 0]]))
        );
        assert_eq!(
            binding.get("MissingRequiredColumns"),
            Some(&json!(["code", "status"]))
        );
    }

    #[test]
    fn student_template_comes_from_the_massar_catalog() {
        assert_eq!(
            get_student_template()
                .ok()
                .as_ref()
                .and_then(|template| template.get("Id"))
                .and_then(Value::as_str),
            Some("massar_students_standard")
        );
    }
}
