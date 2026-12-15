namespace Pencil2.UI;

/// <summary>
/// Semantic icon names mapped to Segoe Fluent Icons / Segoe MDL2 Assets code points.
/// Font glyphs are not mirrored by FlowDirection: use Next/Previous/Back/Forward for
/// directional icons (RTL first), never raw left/right chevrons.
/// </summary>
public static class Icons
{
    public const string Search = "\uE721";
    public const string Refresh = "\uE72C";
    public const string Add = "\uE710";
    public const string Filter = "\uE71C";
    public const string Edit = "\uE70F";
    public const string Close = "\uE711";
    public const string Delete = "\uE74D";
    public const string More = "\uE712";
    public const string Save = "\uE74E";
    public const string Menu = "\uE700";
    public const string Print = "\uE749";
    public const string Settings = "\uE713";
    public const string Import = "\uE896";
    public const string People = "\uE716";
    public const string Export = "\uE898";
    public const string Calendar = "\uE787";
    public const string Document = "\uE8A5";
    public const string Moon = "\uE708";
    public const string SignOut = "\uF3B1";
    public const string Theme = "\uE706";
    public const string Info = "\uE946";
    public const string Warning = "\uE7BA";
    public const string Error = "\uEA39";
    public const string Success = "\uE930";
    public const string CheckMark = "\uE73E";
    public const string ChevronDown = "\uE70D";
    public const string ChevronUp = "\uE70E";

    // Semantic extensions
    public const string Education = "\uE7BE";
    public const string Shield = "\uEA18";
    public const string Sparkles = "\uE734";
    public const string TrendUp = "\uE9D9";
    public const string Layers = "\uE81E";
    public const string Book = "\uE82D";
    public const string Sliders = "\uE9E9";
    public const string Clock = "\uE823";
    public const string Switch = "\uE8AB";
    public const string Preview = "\uE890";
    public const string Hide = "\uED1A";
    public const string BarChart = "\uE9D2";
    public const string Mail = "\uE715";

    /// <summary>Points to the reading end in RTL (ChevronLeft).</summary>
    public const string Next = "\uE76B";

    /// <summary>Points to the reading start in RTL (ChevronRight).</summary>
    public const string Previous = "\uE76C";

    public const string First = Previous + Previous;
    public const string Last = Next + Next;

    /// <summary>Back arrow (points right in RTL).</summary>
    public const string Back = "\uE72A";

    public const string Forward = "\uE72B";
}
