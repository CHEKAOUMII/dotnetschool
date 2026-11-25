// Pencil2 — Import validation exception (D-SF16 / Task 20).
namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Thrown when an imported file fails format or encoding validation during parsing.
/// </summary>
public class ImportValidationException : ImportReadException
{
    public ImportValidationException(string code, string message = "")
        : base(code, message)
    {
    }
}
