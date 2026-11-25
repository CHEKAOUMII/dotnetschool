using System.ComponentModel;

namespace Pencil2.App.Common.Documents;

// The shell owns presentation; feature pages only submit immutable requests.
public interface IDocumentPreviewPresentation : INotifyPropertyChanged
{
    object? ActivePreview { get; }
    bool IsPreviewVisible { get; }
    void BeginClose();
}
