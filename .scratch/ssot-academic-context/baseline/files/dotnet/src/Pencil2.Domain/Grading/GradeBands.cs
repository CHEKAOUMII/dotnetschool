// Pencil2 — Grade bands SSOT (D-SF7 / Task 11).
namespace Pencil2.Domain.Grading;

public enum GradeBand
{
    Poor,
    Pass,
    Average,
    Good,
    Excellent,
}

public static class GradeBands
{
    public const double Excellent = 16.0;
    public const double Good = 14.0;
    public const double Average = 12.0;
    public const double Pass = 10.0;

    public const double ExcellentThreshold = Excellent;
    public const double GoodThreshold = Good;
    public const double AverageThreshold = Average;
    public const double PassThreshold = Pass;

    public static GradeBand Classify(double value)
    {
        double rounded = GradeValues.Round2(value);
        if (rounded >= ExcellentThreshold)
        {
            return GradeBand.Excellent;
        }

        if (rounded >= GoodThreshold)
        {
            return GradeBand.Good;
        }

        if (rounded >= AverageThreshold)
        {
            return GradeBand.Average;
        }

        if (rounded >= PassThreshold)
        {
            return GradeBand.Pass;
        }

        return GradeBand.Poor;
    }
}
