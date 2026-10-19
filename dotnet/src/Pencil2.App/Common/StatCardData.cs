// Shared staff/students reconstruction (§4): stat-tile row model.
using System.Windows.Input;

namespace Pencil2.App.Common;

/// <summary>One tile in a <see cref="StatCardRow"/> (value/label/accent + click filter).</summary>
public sealed record StatCardData(
    string Glyph,
    string Value,
    string Label,
    string AccentKey = "Pencil.Primary",
    ICommand? Command = null,
    bool IsSelected = false);
