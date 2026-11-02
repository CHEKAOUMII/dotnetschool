# 01 — إصلاح القائمة المنسدلة المجمّعة لمرشحي الأستاذ

Status: ready-for-agent
Spec: ../spec.md §7.4
Blocked by: —

## المشكلة
في `ImportCenterView.xaml` (السطور 608–624) تعرض القائمة عناوين المجموعات «المادة: …»
دون أسماء الأساتذة تحتها.

## المطلوب
1. إعادة إنتاج الخلل بوثيقة FET فيها أساتذة غير مطابقين.
2. تحديد السبب: نمط `ComboBoxItem` أو `GroupItem` في السمة، أو
   `VirtualizingPanel.IsVirtualizingWhenGrouping`، أو `DisplayMemberPath`.
3. إصلاح يُظهر العناصر تحت كل عنوان، مع بقاء `IsTextSearchEnabled` يعمل.

## معايير القبول
- كل مجموعة تعرض أساتذتها، والاختيار يحدّث `SelectedTeacherId`.
- لا تغيير في سلوك باقي القوائم في التطبيق.
