using Pencil2.Domain.Common;

namespace Pencil2.App.Common.Documents;

internal sealed class DocumentOutputLimitException() : UserFacingException(
    "الوثيقة تتجاوز حدود المعاينة المدعومة. قلّل نطاق النتائج أو طول المحتوى ثم حاول مجددًا.")
{
    public override string Code => "DocumentOutput.TooLarge";
}
