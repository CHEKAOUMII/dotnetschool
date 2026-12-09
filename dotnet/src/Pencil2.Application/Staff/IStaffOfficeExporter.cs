namespace Pencil2.Application.Staff;

public enum StaffOfficeFormat
{
    Excel,
    Word,
}

public sealed record StaffOfficeDocument(
    string Title,
    string SchoolYear,
    string Context,
    string? Statement,
    IReadOnlyList<string> Headers,
    IReadOnlyList<string[]> Rows,
    IReadOnlyList<string> Signatures,
    bool IsFrench,
    bool Landscape,
    string? SchoolName);

public interface IStaffOfficeExporter
{
    void Write(string path, StaffOfficeDocument document, StaffOfficeFormat format, CancellationToken ct);
}
