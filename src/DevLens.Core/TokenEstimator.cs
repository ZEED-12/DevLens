namespace DevLens.Core;

/// <summary>تقدير تقريبي للتوكنز (~4 أحرف/توكن للأكواد). ليس عدّاً دقيقاً لأي مزوّد معيّن.</summary>
public static class TokenEstimator
{
    public static int Estimate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return (int)Math.Ceiling(text.Length / 3.8);
    }
}
