# 09 — `ArabicNameSimilarity` (للاقتراح فقط)

Status: ready-for-agent
Spec: ../spec.md §6
Blocked by: —

## المطلوب
- `Normalize(string)`: توحيد الهمزات، وة←ه، وى←ي، وحذف التطويل والتشكيل
  والرموز، والأرقام إلى لاتينية، وضغط المسافات، وإزالة «ال» في بداية الكلمات.
- `Score(a, b)`: الأكبر بين Jaro-Winkler وتشابه المجموعات (token-set)، بين 0 و1.
- إعادة استعمال `LookupNormalizer` و`ImportNormalizer` حيث أمكن.

## معايير القبول
- `ArabicNameSimilarityTests`: «أحمد دمسيري» و«احمد الدمسيري» ≥ 0.85، و
  «دمسيري أحمد» و«أحمد دمسيري» ≥ 0.9، واسمان مختلفان < 0.6.
- لا يُستدعى من `FetTeacherResolver.Resolve`.
