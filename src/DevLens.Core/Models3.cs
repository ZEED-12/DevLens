namespace DevLens.Core;

/// <summary>جلسة «مشروع جديد»: أجزاء من عدة مشاريع ← مراجعة على الشجرة ← 10 أسئلة ← بناء في مجلد جديد.</summary>
public class BuildSession
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Idea { get; set; } = "";
    public string Status { get; set; } = "picking";   // picking | review | questions | ready | built
    public string PartsJson { get; set; } = "[]";
    public string ChangesJson { get; set; } = "[]";
    public string QuestionsJson { get; set; } = "[]";
    public string AiQuestionsJson { get; set; } = "[]";
    public string AiNote { get; set; } = "";
    public string Output { get; set; } = "";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>عدّاد التوكنز: كم رجع فعلاً مقابل حجم الملفات الكاملة التي أُخذ منها الجواب.</summary>
public class TokenStat
{
    public long Id { get; set; }
    public string Day { get; set; } = "";
    public string Tool { get; set; } = "";
    public long Calls { get; set; }
    public long Sent { get; set; }
    public long Full { get; set; }
}
