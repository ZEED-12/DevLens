using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace DevLens.Desktop;

/// <summary>دعم العربية: ترجمة نصوص الواجهة الثابتة وقت التشغيل + RTL. اللغة تُحفظ في settings.json.</summary>
public static class Loc
{
    public static bool Arabic { get; private set; } = true;
    static string _file = "";
    static readonly ConditionalWeakTable<DependencyObject, Dictionary<string, string>> Orig = new();

    public static void Init(string dataDir)
    {
        _file = Path.Combine(dataDir, "settings.json");
        bool dark = Theme.WindowsDark(); try { if (File.Exists(_file)) { var r = JsonDocument.Parse(File.ReadAllText(_file)).RootElement; if (r.TryGetProperty("lang", out var l)) Arabic = l.GetString() != "en"; if (r.TryGetProperty("theme", out var t)) { dark = t.GetString() == "dark"; _theme = true; } } } catch { } Theme.Set(dark);
    }
    static bool _theme; public static void SaveTheme() { _theme = true; Save(); }
    public static void Save() { try { var o = new Dictionary<string, string> { ["lang"] = Arabic ? "ar" : "en" }; if (_theme) o["theme"] = Theme.Dark ? "dark" : "light"; File.WriteAllText(_file, JsonSerializer.Serialize(o)); } catch { } }
    public static void Toggle(Window w) { Arabic = !Arabic; Save(); Apply(w); }

    public static string T(string s) => Arabic && Ar.TryGetValue(s, out var v) ? v : s;

    /// <summary>ترجمة رسائل الحالة الديناميكية (مطابقة تامة أو بادئة).</summary>
    public static string Dyn(string s)
    {
        if (!Arabic || string.IsNullOrEmpty(s)) return s;
        if (Ar.TryGetValue(s, out var v)) return v;
        foreach (var (k, a) in Prefix) if (s.StartsWith(k)) return a + s[k.Length..];
        return s;
    }

    static readonly (string, string)[] Bin =
    {
        ("Can do (import evidence, not proof of use):", "يقدر يسوي، حسب الدوال المستوردة وليس إثبات استخدام"), ("Another process's memory", "ذاكرة برامج أخرى"), ("Keyboard/mouse capture", "التقاط لوحة المفاتيح والماوس"), ("Services / drivers", "خدمات وتعريفات"), ("Loads code at runtime", "تحميل كود وقت التشغيل"), ("Calls native code", "نداء كود أصلي"), ("Starts programs", "تشغيل برامج"), ("Raises privileges", "رفع الصلاحيات"), ("Debugger checks", "فحص وجود منقّح"), ("Screen capture", "تصوير الشاشة"),
        ("- Network", "- الشبكة"), ("- Files", "- الملفات"), ("- Registry", "- سجل ويندوز"), ("- Encryption", "- التشفير"), ("- Graphics", "- الرسوميات"), ("- Clipboard", "- الحافظة"), ("Worth reading first:", "والأهم أولاً"), (" functions.", " دالة،"), ("Addresses:", "عناوين:"), ("Packed/unusual sections:", "أقسام مضغوطة أو غير معتادة:"), ("Not executed: runtime behaviour is unknown.", "لم نشغّله، فسلوكه أثناء التشغيل غير معروف"), ("(full C# recovery possible)", "(يمكن استرجاع كود C# كامل)"),
    };
    public static string Binary(string t) { if (Arabic) foreach (var (a, b) in Bin) t = t.Replace(a, (a.StartsWith("- ") ? "- \u202B" + b[2..] : "\u202B" + b) + "\u202C"); return t; }

    public static void Apply(Window w)
    {
        w.FlowDirection = Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Walk(w);
        w.Title = Arabic ? "DevLens — افهم. اربط. ابنِ." : "DevLens — Understand. Connect. Build.";
    }

    static void Walk(DependencyObject d)
    {
        Tr(d);
        foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) Walk(c);
        if (d is ContentControl cc && cc.Content is DependencyObject co && !(cc is Window)) Walk(co);
    }

    static void Tr(DependencyObject d)
    {
        Set(d, "text", d is TextBlock tb && !BindingOperations.IsDataBound(tb, TextBlock.TextProperty) ? tb.Text : null, v => ((TextBlock)d).Text = v);
        if (d is HeaderedContentControl h && h.Header is string hd) Set(d, "head", hd, v => h.Header = v);
        if (d is ContentControl c && c is not Window && !BindingOperations.IsDataBound(c, ContentControl.ContentProperty)) Set(d, "content", c.Content as string, v => c.Content = v);
        if (d is TextBox or ComboBox && ((FrameworkElement)d).Tag is string tg) Set(d, "tag", tg, v => ((FrameworkElement)d).Tag = v);
        if (d is FrameworkElement fe && fe.ToolTip is string tip) Set(d, "tip", tip, v => fe.ToolTip = v);
    }

    static void Set(DependencyObject d, string slot, string? current, Action<string> setter)
    {
        if (current == null) return;
        var map = Orig.GetOrCreateValue(d);
        if (!map.TryGetValue(slot, out var orig)) { orig = current; map[slot] = orig; }
        else if (current != orig && current != T(orig) && current != (Ar.TryGetValue(orig, out var a) ? a : orig)) { map[slot] = orig = current; }
        setter(Arabic && Ar.TryGetValue(orig, out var ar) ? ar : orig);
    }

    static readonly (string, string)[] Prefix =
    {
        ("Recovered:", "استخرجنا:"), ("Import failed:", "فشل الاستيراد:"), ("Nothing is selected from ", "ما اخترت شيئاً من "), ("Folder not found:", "المجلد غير موجود:"), ("Imported '", "تم استيراد '"), ("Imported and indexed", "تم استيراد وفهرسة"), ("Indexed:", "تمت الفهرسة:"), ("Indexing '", "جارٍ فهرسة '"), ("Indexing", "جارٍ الفهرسة"),
        ("Import failed:", "فشل الاستيراد:"), ("Error:", "خطأ:"), ("Provider '", "المزوّد '"), ("Connected (", "تم الربط ("), ("Context ready", "السياق جاهز"),
        ("Plan ready", "الخطة جاهزة"), ("Integration blocked:", "الدمج محجوب:"), ("Select exactly two", "اختر عقدتين بالضبط"), ("Importing", "جارٍ الاستيراد"),
        ("Cloning", "جارٍ الاستنساخ"), ("Extracting", "جارٍ فك الضغط"), ("Planning", "جارٍ التخطيط"), ("Static analysis", "اكتمل التحليل الثابت"),
    };

    static readonly Dictionary<string, string> Ar = new()
    {
        ["Import folder"] = "استيراد مجلد", ["Import ZIP"] = "استيراد ZIP", ["Clone GitHub"] = "استنساخ من GitHub", ["Cancel"] = "إلغاء",
        ["Home"] = "الرئيسية", ["Projects"] = "المشاريع", ["Project Tree"] = "شجرة المشاريع", ["Dependency Graph"] = "رسم الاعتماديات", ["Merge Studio"] = "استوديو الدمج",
        ["Code Intelligence"] = "ذكاء الكود", ["Reverse Engineering"] = "الهندسة العكسية", ["AI Assistant"] = "المساعد الذكي", ["Plugins"] = "الإضافات", ["History"] = "السجل", ["Connect to Claude"] = "الربط مع Claude",
        ["Understand. Connect. Build."] = "افهم. اربط. ابنِ.", ["Recent operations"] = "آخر العمليات", ["No operations yet."] = "لا توجد عمليات بعد.",
        ["Quick start"] = "ابدأ بسرعة", ["① Add a project"] = "① أضف مشروعاً", ["② See its tree"] = "② شاهد شجرته", ["③ Add an AI"] = "③ أضف ذكاءً اصطناعياً", ["④ Connect Claude"] = "④ اربط Claude",
        ["Pick a folder; it is indexed automatically"] = "اختر مجلداً وتتم فهرسته تلقائياً", ["Open the visual map of your projects"] = "افتح الخريطة المرئية لمشاريعك", ["OpenAI, Claude, Ollama… as a plugin"] = "OpenAI أو Claude أو Ollama… كإضافة", ["Let Claude Desktop search your projects"] = "خلّ Claude Desktop يبحث في مشاريعك",
        ["Show archived"] = "عرض المؤرشف", ["Index / Re-index"] = "فهرسة / إعادة فهرسة", ["Force full re-index"] = "فهرسة كاملة إجبارية", ["Archive / Restore"] = "أرشفة / استعادة", ["Remove from DevLens"] = "حذف من DevLens", ["Inspector"] = "التفاصيل",
        ["Project Tree Intelligence"] = "شجرة المشاريع الذكية", ["Add to tree"] = "إضافة للشجرة", ["Remove"] = "إزالة", ["Expand 1 level"] = "فتح مستوى", ["Collapse"] = "طيّ الكل", ["Analyze 2"] = "تحليل العقدتين", ["Connect 2"] = "ربط العقدتين",
        ["Delete line"] = "حذف الخط", ["Undo"] = "تراجع", ["← Back"] = "← رجوع", ["🗑 Delete"] = "🗑 حذف", ["Fit view"] = "ملاءمة العرض", ["Save note/label"] = "حفظ الملاحظة", ["★ Bookmark"] = "★ علامة", ["→ Merge Studio"] = "← استوديو الدمج",
        ["Dependency Graph (module level)"] = "رسم الاعتماديات (على مستوى الوحدات)", ["Build graph"] = "ارسم", ["Merge Studio"] = "استوديو الدمج", ["Source "] = "المصدر ", ["→ Destination "] = "← الوجهة ",
        ["Selected components (paths in source, one per line; empty = whole project)"] = "الأجزاء المحددة (مسارات في المصدر، كل سطر مسار؛ فاضي = المشروع كله)", ["Target folder "] = "المجلد الهدف ", ["Include dependencies"] = "تضمين الاعتماديات", ["Allow overwriting conflicts"] = "السماح بالكتابة فوق التعارضات",
        ["1 · Build plan"] = "١ · أنشئ الخطة", ["2 · Preview diff"] = "٢ · معاينة الفروقات", ["I reviewed the plan and diff — approve"] = "راجعت الخطة والفروقات — موافق", ["3 · Apply (isolated copy)"] = "٣ · طبّق (نسخة معزولة)", ["4 · Validate"] = "٤ · تحقّق", ["Rollback"] = "تراجع", ["Open folder"] = "افتح المجلد",
        ["Local retrieval only. Nothing is sent anywhere. Review the context package, then copy it yourself."] = "استرجاع محلي فقط. لا يُرسل شيء لأي جهة. راجع السياق ثم انسخه بنفسك.", ["Retrieve context"] = "استرجع السياق", ["Search only the selected project"] = "ابحث في المشروع المحدد فقط", ["Copy context to clipboard"] = "نسخ السياق", ["Forget sent chunks"] = "نسيان المقاطع المرسلة",
        ["Reverse Engineering — static analysis"] = "الهندسة العكسية — تحليل ثابت", ["Browse & analyze"] = "تصفّح وحلّل", ["Analyze"] = "حلّل", ["Ask AI about this report →"] = "اسأل الذكاء عن هذا التقرير ←", ["External tools"] = "أدوات خارجية", ["Open"] = "فتح",
        ["Retrieved code"] = "الكود المسترجع", ["Binary report"] = "تقرير الملف التنفيذي", ["Prepare context"] = "جهّز السياق", ["I reviewed the context above and consent to send it to this provider"] = "راجعت السياق وأوافق على إرساله لهذا المزوّد", ["Send"] = "إرسال", ["Answer"] = "الإجابة",
        ["Proposed changes → project "] = "التعديلات المقترحة ← مشروع ", ["Refresh diff"] = "تحديث الفروقات", ["Approve this diff"] = "أوافق على هذه الفروقات", ["Apply (with backup)"] = "طبّق (مع نسخة احتياطية)",
        ["Install .zplugin file…"] = "تثبيت ملف .zplugin…", ["Add any AI as a plugin"] = "أضف أي ذكاء اصطناعي كإضافة", ["Uses API key"] = "يستخدم مفتاح API", ["Create & install"] = "أنشئ وثبّت", ["Test connection"] = "اختبار الاتصال", ["Enable / Disable"] = "تفعيل / تعطيل", ["API key (advanced)"] = "مفتاح API (متقدم)", ["Uninstall"] = "إزالة",
        ["Ready-made plugins (bundled)"] = "إضافات جاهزة (مرفقة)", ["Install"] = "تثبيت",
        ["Connect DevLens to Claude"] = "ربط DevLens مع Claude", ["Add to Claude Desktop"] = "أضِف إلى Claude Desktop", ["Copy command for Claude Code"] = "انسخ أمر Claude Code", ["Test the connection"] = "اختبر الاتصال", ["Open Claude Desktop config folder"] = "افتح مجلد إعدادات Claude",
        ["Ask Claude Desktop ←"] = "اسأل Claude Desktop ←", ["Opens Claude Desktop with a ready question; Claude reads the report through the DevLens connector"] = "يفتح Claude Desktop بسؤال جاهز؛ وClaude يقرأ التقرير عبر موصل DevLens", ["Approvals"] = "الموافقات", ["Approve and apply"] = "وافق وطبّق", ["Reject"] = "رفض", ["Refresh"] = "تحديث", ["Allow build (runs project code)"] = "السماح بالبناء (يشغّل كود المشروع)", ["Hint: changes proposed by an AI through MCP. Nothing is written until you approve."] = "تلميح: تعديلات اقترحها الذكاء الاصطناعي عبر MCP. ما ينكتب شيء إلا بموافقتك.", ["Language"] = "اللغة", ["English"] = "English", ["العربية"] = "العربية",
        ["Ready"] = "جاهز", ["Select a node. Ctrl+click to select several. Double-click (or ▸) to expand."] = "اختر عقدة. Ctrl+نقر لتحديد أكثر من واحدة. نقر مزدوج (أو ▸) للفتح.",
        ["Pick an indexed project and press Build graph. Edges = imports between top-level modules (C# namespaces, JS/TS relative imports). Red = circular dependency."] = "اختر مشروعاً مفهرساً واضغط ارسم. الأسهم = استيراد بين الوحدات. الأحمر = اعتمادية دائرية.",
        ["No context retrieved yet."] = "لم يُسترجع سياق بعد.", ["Import a project to begin."] = "استورد مشروعاً لتبدأ.",
        ["Press 'Prepare context' to see exactly what would be sent."] = "اضغط «جهّز السياق» لتشوف بالضبط ما سيُرسل.",
        ["Pick an EXE / DLL / SYS / MSI / ELF file. Files are analysed statically only — they are never executed."] = "اختر ملف EXE / DLL / SYS / MSI / ELF. التحليل ثابت فقط — لا يُنفَّذ الملف أبداً.",
        ["1) Choose source/destination (indexed). 2) Paste selected paths (one per line; empty line = whole project) or send them from the Project Tree. 3) Build plan."] = "١) اختر المصدر والوجهة (مفهرسَين). ٢) الصق المسارات (سطر لكل مسار؛ فاضي = المشروع كله) أو أرسلها من الشجرة. ٣) أنشئ الخطة.",
        ["Dynamic analysis (sandboxed execution, process/registry/network monitoring) is NOT implemented. Binaries are never executed by DevLens. Decompilation is delegated to external tools above; DevLens does not claim to decompile executables."] = "التحليل الديناميكي (التشغيل المعزول ومراقبة العمليات والسجل والشبكة) غير منفّذ. DevLens لا يشغّل أي ملف تنفيذي. فكّ الترجمة يتم عبر الأدوات الخارجية أعلاه.",
        ["No online marketplace is configured, so none is shown. Install a local .zplugin: you will see its permissions and signature status before anything is installed. Plugins are declarative (no code runs from them)."] = "لا يوجد سوق إضافات أونلاين. ثبّت ملف .zplugin محلي: تشوف صلاحياته وتوقيعه قبل التثبيت. الإضافات تصريحية (لا يُنفَّذ منها أي كود).",
        ["openai-compatible = OpenAI, OpenRouter, LM Studio, Groq, DeepSeek… · ollama = local models · anthropic = Claude API · gemini = Google · cli = an installed tool such as 'claude -p' (Claude Code, uses your signed-in subscription)."] = "openai-compatible = OpenAI وOpenRouter وLM Studio وGroq وDeepSeek… · ollama = نماذج محلية · anthropic = Claude API · gemini = Google · cli = أداة مثبّتة مثل 'claude -p' (Claude Code باشتراكك).",
        ["New project"] = "مشروع جديد",
        ["My projects"] = "مشاريعي",
        ["Reverse engineering"] = "الهندسة العكسية",
        ["Connect an AI"] = "اربط ذكاءً اصطناعياً",
        ["Advanced"] = "متقدم",
        ["Code search"] = "البحث في الكود",
        ["What do you want to do?"] = "وش تبي تسوي؟",
        ["Pick parts of two projects or more and join them into one"] = "اختر أجزاء من مشروعين أو أكثر وادمجها في مشروع واحد",
        ["Understand a program"] = "افهم برنامجاً",
        ["Open an EXE or DLL and read its code"] = "افتح ملف EXE أو DLL واقرأ كوده",
        ["Add a project"] = "أضف مشروعاً",
        ["Pick a folder, or drop it on this window"] = "اختر مجلداً، أو اسحبه إلى النافذة",
        ["Your AI read {0:N0} tokens instead of {1:N0}: {2}% saved over {3:N0} requests."] = "ذكاؤك قرأ {0:N0} توكن بدل {1:N0}: وفّرت {2}% في {3:N0} طلب.",
        ["Start over"] = "ابدأ من جديد",
        ["1  Parts"] = "١  الأجزاء",
        ["2  Review"] = "٢  المراجعة",
        ["3  Ten questions"] = "٣  عشرة أسئلة",
        ["4  Build"] = "٤  البناء",
        ["Project name"] = "اسم المشروع",
        ["The idea, in your words (optional)"] = "الفكرة بكلامك (اختياري)",
        ["① Pick the first project"] = "اختر المشروع الأول",
        ["＋ Add another project"] = "أضف مشروعاً ثانياً",
        ["From my computer…"] = "من جهازي…",
        ["From a link"] = "من رابط",
        ["Projects already in DevLens"] = "مشاريع موجودة في DevLens",
        ["GitHub, GitLab, Codeberg or Bitbucket link"] = "رابط GitHub أو GitLab أو Codeberg أو Bitbucket",
        ["Make base"] = "خلّه الأساس",
        ["Base project"] = "المشروع الأساس",
        ["Added project"] = "مشروع مضاف",
        ["files"] = "ملف",
        ["Let an AI review the merge"] = "خلّ الذكاء يراجع الدمج",
        ["It marks its suggested edits on the tree. Nothing is written yet."] = "يعلّم التعديلات المقترحة على الشجرة. ما ينكتب شيء الحين.",
        ["Ask Claude"] = "اسأل Claude",
        ["Ask"] = "اسأل",
        ["I agree to send the text below to it"] = "أوافق على إرسال النص التالي له",
        ["What will be sent"] = "وش بينرسل",
        ["Worth knowing"] = "انتبه لهذي",
        ["Let DevLens choose the rest"] = "خلّ DevLens يختار الباقي",
        ["Everything is ready. The result goes to a new folder; your projects stay as they are."] = "كل شيء جاهز. الناتج في مجلد جديد، ومشاريعك الأصلية تبقى كما هي.",
        ["New folder"] = "المجلد الجديد",
        ["Change…"] = "تغيير…",
        ["Build the project"] = "ابنِ المشروع",
        ["See it in the tree"] = "شوفه في الشجرة",
        ["Start the AI work"] = "ابدأ شغل الذكاء",
        ["Continue with Claude"] = "كمّل مع Claude",
        ["Start"] = "ابدأ",
        ["I agree to send this project's brief and related code to it"] = "أوافق على إرسال ملخص المشروع والكود المرتبط له",
        ["How the new project will look"] = "شكل المشروع الجديد",
        ["● base   "] = "● أساس   ",
        ["● added   "] = "● مضاف   ",
        ["● needed by a part   "] = "● يحتاجه جزء   ",
        ["● merged   "] = "● مدموج   ",
        ["● AI   "] = "● الذكاء   ",
        ["● left out"] = "● مستبعد",
        ["Pick a project and its tree appears here."] = "اختر مشروعاً وتظهر شجرته هنا.",
        ["Next"] = "التالي",
        ["I approve"] = "موافق، كمّل",
        ["Back"] = "رجوع",
        ["added"] = "مضاف",
        ["needed by a part"] = "يحتاجه جزء",
        ["merged"] = "مدموج",
        ["adjusted"] = "معدّل",
        ["AI will write"] = "يكتبه الذكاء",
        ["AI will edit"] = "يعدّله الذكاء",
        ["left out"] = "مستبعد",
        ["New file"] = "ملف جديد",
        ["Edit"] = "تعديل",
        ["Leave out"] = "استبعاد",
        ["Note"] = "ملاحظة",
        ["All my models together"] = "كل النماذج عندي مع بعض",
        ["{0} files: {1} from the base · {2} added · {3} merged or adjusted · {4} left out"] = "{0} ملف: {1} من الأساس · {2} مضاف · {3} مدموج أو معدّل · {4} مستبعد",
        ["Not found in the sources: "] = "غير موجود في المشاريع: ",
        ["{0} questions still need an answer. Answer them, or let DevLens choose."] = "باقي {0} أسئلة بدون جواب. جاوبها، أو خلّ DevLens يختار.",
        ["{0} of 10 answered"] = "جاوبت {0} من 10",
        ["Decide what is best"] = "اختر الأفضل",
        ["answered in a form that could not be read"] = "رد بصيغة ما انقرأت",
        ["✔ Built: {0} files. Your original projects were not touched."] = "✔ انبنى: {0} ملف. مشاريعك الأصلية ما تغيّر فيها شيء.",
        ["Syntax check passed."] = "فحص الصياغة سليم.",
        ["Syntax check found problems:"] = "فحص الصياغة لقى مشاكل:",
        ["{0} change(s) are left for the AI to write. Start it below; each edit waits for your approval."] = "باقي {0} تعديل يكتبه الذكاء. ابدأه من تحت، وكل تعديل ينتظر موافقتك.",
        ["Discard this draft and start again?"] = "نحذف هذه المسودة ونبدأ من جديد؟",
        ["Where should the new project be created?"] = "وين ننشئ المشروع الجديد؟",
        ["Select a project folder"] = "اختر مجلد المشروع",
        ["Pick a first project."] = "اختر المشروع الأول.",
        ["Add folder"] = "أضف مجلداً",
        ["Add ZIP"] = "أضف ZIP",
        ["Update"] = "تحديث",
        ["Read what changed since last time"] = "يقرأ ما تغيّر منذ آخر مرة",
        ["Read everything again"] = "اقرأ كل شيء من جديد",
        ["Indexed"] = "جاهز",
        ["Not indexed"] = "لم يُقرأ بعد",
        ["Indexing…"] = "تجري القراءة…",
        ["Failed"] = "فشل",
        ["The program is read, never run."] = "نقرأ البرنامج فقط، ولا نشغّله أبداً.",
        ["Open a program…"] = "افتح برنامجاً…",
        ["Path of an EXE, DLL, SYS, SO or ASAR file"] = "مسار ملف EXE أو DLL أو SYS أو SO أو ASAR",
        ["Functions"] = "الدوال",
        ["Text inside it"] = "النصوص داخله",
        ["Who uses…"] = "من يستخدم…",
        ["Search: a name, a Windows function, or text"] = "ابحث: اسم، دالة ويندوز، أو نص",
        ["Overview"] = "نظرة عامة",
        ["Every detail"] = "كل التفاصيل",
        ["Ask Claude about it"] = "اسأل Claude عنه",
        ["Copy the whole program"] = "انسخ البرنامج كاملاً",
        ["An exact copy that runs, all of its recoverable code, and a new build"] = "نسخة طبق الأصل تشتغل، وكل كوده اللي ينقدر يُستخرج، وبناؤه من جديد",
        ["Open the copy's folder"] = "افتح مجلد النسخة",
        ["Copying the program and recovering its code…"] = "ننسخ البرنامج ونستخرج كوده…",
        ["Building the recovered program…"] = "نبني البرنامج من الكود المستخرج…",
        ["✔ The whole program is copied."] = "✔ انتسخ البرنامج كاملاً.",
        ["The whole program is copied."] = "انتسخ البرنامج كاملاً.",
        ["original = the program exactly as it is, ready to run. The other folders are its code."] = "مجلد original فيه البرنامج نفسه طبق الأصل وجاهز للتشغيل. وباقي المجلدات كوده.",
        ["This program is fully compiled, so there is no code to edit and build."] = "هذا البرنامج مترجم بالكامل، فما فيه كود يتعدّل وينبني.",
        ["To change it: open the copy in VS Code, edit, then press Ctrl+Shift+B to build."] = "عشان تعدّل عليه: افتح النسخة في VS Code، عدّل، ثم اضغط Ctrl+Shift+B للبناء.",
        ["Open in VS Code"] = "افتح في VS Code", ["Opened in VS Code."] = "انفتح في VS Code.", ["VS Code is not installed on this computer."] = "برنامج VS Code مو مثبّت على جهازك.",
        ["Rebuilt from the recovered code: {0}"] = "انبنى من الكود المستخرج: {0}",
        ["{0} error(s) stop the recovered code from building:"] = "{0} خطأ يمنع الكود المستخرج من البناء:",
        ["These parts did not build from code, so their original file is used: {0}"] = "هذي الأجزاء ما انبنت من الكود، فاستخدمنا ملفها الأصلي: {0}",
        ["DevLens will copy the whole program, recover its code, and build it again on this computer.\n\nContinue only if you trust the program, and you own it or are allowed to do this. Copyright notices and licence checks stay as they are."] = "بننسخ البرنامج كاملاً، ونستخرج كوده، ونبنيه من جديد على جهازك.\n\nكمّل بس إذا تثق بالبرنامج، وهو لك أو مسموح لك تسوي هذا. إشعارات الحقوق وفحص الترخيص تبقى كما هي.",
        ["Then your AI reads the recovered code to explain it and fix build errors."] = "بعدها يقرأ الذكاء الكود المستخرج ويشرحه ويصلح أخطاء البناء.",
        ["{0} fix(es) are waiting in Approvals. After you approve them, press the project and choose Build."] = "{0} إصلاح ينتظر في الموافقات. بعد ما توافق، اضغط المشروع واختر «ابنِه».",
        ["Show file location"] = "إظهار موقع الملف", ["Copy the path"] = "انسخ المسار", ["Everything about it"] = "كل شيء عنه", ["Show its tree"] = "اعرض شجرته", ["Build it"] = "ابنِه", ["Archive"] = "أرشفه", ["Restore"] = "رجّعه", ["The path is copied."] = "انتسخ المسار.", ["The clipboard is busy. Try again."] = "الحافظة مشغولة. جرّب مرة ثانية.",
        ["The proposal changed after it was shown. Review it again."] = "تغيّر الاقتراح بعد ما ظهر لك. راجعه مرة ثانية.",
        ["Search…"] = "ابحث…", ["Line name"] = "اسم الخط", ["Your own name for it"] = "اسم من عندك", ["Note"] = "ملاحظة",
        ["Project tree"] = "شجرة المشروع", ["Choose a project"] = "اختر مشروعاً", ["Only this project is shown"] = "يظهر هذا المشروع فقط", ["Compare with…"] = "قارنه بمشروع…", ["Shows a second project next to it"] = "يعرض مشروعاً ثانياً بجانبه", ["Only this project"] = "هذا المشروع فقط",
        ["Compare with another version…"] = "قارنه بنسخة ثانية…",
        ["Ask another AI"] = "اسأل ذكاءً آخر",
        ["Approve all of this project"] = "وافق على كل تعديلات هذا المشروع",
        ["Apply {0} edits to {1}? A backup of each file is kept."] = "نطبّق {0} تعديل على {1}؟ نحفظ نسخة احتياطية من كل ملف.",
        ["Paste a repository link first."] = "الصق رابط المستودع أولاً.",
        ["New suggestions arrived from your AI."] = "وصلت اقتراحات جديدة من الذكاء.",
        ["The new project is ready."] = "المشروع الجديد جاهز.",
        ["Building the new project…"] = "نبني المشروع الجديد…",
        ["Reading the program…"] = "نقرأ البرنامج…",
        ["Recovering the code…"] = "نستخرج الكود…",
        ["Comparing…"] = "نقارن…",
        ["Your AI is reviewing the merge…"] = "الذكاء يراجع الدمج…",
        ["Your AI is writing the changes…"] = "الذكاء يكتب التعديلات…",
        ["Updating the index for the new version…"] = "نحدّث الفهرس للنسخة الجديدة…",
        ["Static analysis complete."] = "خلص التحليل.",
        ["Analyse a file first."] = "افتح برنامجاً أولاً.",
        ["The request is copied. Paste it into Claude (Ctrl+V) if the box is empty."] = "نسخنا الطلب. إذا كان المربع فاضياً في Claude الصقه (Ctrl+V).",
        ["The request is copied. Paste it into any AI connected to DevLens."] = "نسخنا الطلب. الصقه في أي ذكاء مربوط مع DevLens.",
        ["Tick the consent box: you must approve what is sent."] = "علّم على مربع الموافقة قبل الإرسال.",
        ["Run a real build"] = "جرّب بناءه فعلياً", ["Running a real build…"] = "نبنيه فعلياً…", ["The build succeeded."] = "نجح البناء.", ["The build failed. Ask your AI to fix it."] = "فشل البناء. خلّ الذكاء يصلحه.", ["A real build runs build scripts from these projects on your computer. Continue only if you trust them."] = "البناء الفعلي يشغّل سكربتات هذه المشاريع على جهازك. كمّل فقط إذا تثق فيها.",
        ["MCP connected"] = "MCP متصل",
        ["MCP not connected"] = "MCP غير متصل",
        ["MCP is not running"] = "MCP ما يشتغل",
        ["DevLens.Mcp.exe did not answer. Reinstall DevLens."] = "خادم الربط ما رد. أعد تثبيت DevLens.",
        ["Press here and choose your AI"] = "اضغط هنا واختر الذكاء",
        ["ready"] = "جاهز",
        ["in use now by {0}"] = "يستخدمه الآن: {0}",
        ["Choose the AI"] = "اختر الذكاء",
        ["Claude inside DevLens"] = "Claude داخل DevLens",
        ["Works right here. One press and the answer appears."] = "يشتغل هنا مباشرة. ضغطة وحدة ويطلع الجواب.",
        ["Linked. Restart it once if you just linked it."] = "مربوط. إذا ربطته توّك، سكّره وافتحه مرة.",
        ["Not linked yet"] = "مو مربوط",
        ["In use"] = "مختار",
        ["Use this"] = "استخدمه",
        ["Link and use"] = "اربطه واستخدمه",
        ["{0} is linked. Close it fully and open it again."] = "تم ربط {0}. سكّره بالكامل وافتحه من جديد.",
        ["You are now using {0}."] = "الآن تستخدم {0}.",
        ["Claude is starting…"] = "نشغّل Claude…",
        ["Claude is looking at the merge… ({0})"] = "Claude يراجع الدمج… ({0})",
        ["Claude is writing a change… ({0})"] = "Claude يكتب تعديل… ({0})",
        ["Claude is reading the code… ({0})"] = "Claude يقرأ الكود… ({0})",
        ["Claude could not finish:"] = "Claude ما قدر يكمل:",
        ["Ask {0} to review the merge"] = "خلّ {0} يراجع الدمج",
        ["Let {0} write the code"] = "خلّ {0} يكتب الكود",
        ["Ask {0} about it"] = "اسأل {0} عنه",
        ["It reads your parts through MCP and answers here. Uses your Claude account."] = "يقرأ الأجزاء عبر MCP ويرد هنا. يستخدم حسابك في Claude.",
        ["It opens your AI with the request copied: paste it and send."] = "يفتح لك الذكاء والطلب منسوخ: الصقه وأرسله.",
        ["{0} suggestion(s) marked on the tree. Untick what you do not want."] = "{0} اقتراح على الشجرة. شيل الصح عن اللي ما تبيه.",
        ["{0} edit(s) are waiting for your approval."] = "{0} تعديل ينتظر موافقتك.",
        ["Open a program"] = "افتح برنامجاً",
        ["Pick a folder"] = "اختر مجلداً",
        ["Nothing here yet. Press “Pick a folder” to add your first project."] = "ما فيه مشاريع. اضغط «اختر مجلداً» وأضف أول مشروع.",
        ["Choose from my projects"] = "اختر من مشاريعي",
        ["Paste a GitHub link"] = "الصق رابط GitHub",
        ["Write your answer"] = "اكتب جوابك",
        ["Press the one you use. DevLens links it for you."] = "اضغط على اللي تستخدمه، وDevLens يربطه لك.", ["Claude finished. Its answer is on the right; press Overview to go back."] = "خلّص Claude. جوابه في المربع؛ اضغط «نظرة عامة» للرجوع.",
        ["Start HTTP bridge (ChatGPT…)"] = "شغّل جسر HTTP ‏(ChatGPT)", ["Copy generic MCP JSON"] = "انسخ إعداد MCP لأي برنامج", ["Dark mode"] = "الوضع الداكن", ["Light mode"] = "الوضع الفاتح", ["Add your own"] = "أضف مهارتك", ["Your AI receives these the moment it connects. It picks the right one by itself."] = "يستلمها الذكاء أول ما ينربط، ويختار المناسب لحاله.", ["{0} skills and {1} rules"] = "{0} مهارة و{1} قاعدة",
        // hints
        ["Hint: import a project folder first (or drag a folder/ZIP into this window)."] = "تلميح: استورد مجلد مشروع أولاً (أو اسحب مجلداً/ZIP إلى النافذة).",
        ["Hint: select a project, then press Index. After that you can explore it in the Tree and Code Intelligence."] = "تلميح: اختر مشروعاً واضغط فهرسة، وبعدها استكشفه من الشجرة وذكاء الكود.",
        ["Hint: click a node to see details · Ctrl+click two nodes then Connect · right-click for more · ← Back undoes your last step."] = "تلميح: انقر عقدة لعرض تفاصيلها · Ctrl+نقر على عقدتين ثم «ربط» · انقر يمين لخيارات أكثر · «رجوع» يتراجع عن آخر خطوة.",
        ["Hint: boxes are modules, arrows are imports, red = circular dependency."] = "تلميح: المربعات وحدات، الأسهم استيراد، الأحمر = اعتمادية دائرية.",
        ["Hint: combine parts of one project into another safely — nothing changes until you approve, and it happens in a copy."] = "تلميح: ادمج أجزاء من مشروع في آخر بأمان — لا يتغير شيء قبل موافقتك، وكله يتم في نسخة.",
        ["Hint: ask a question in plain words; DevLens finds the relevant code locally."] = "تلميح: اسأل بكلمات عادية؛ DevLens يلقى الكود المناسب محلياً.",
        ["Hint: analyse an .exe/.dll without running it."] = "تلميح: حلّل ملف exe/dll بدون تشغيله.",
        ["Hint: pick a provider, ask, review exactly what will be sent, tick consent, send."] = "تلميح: اختر مزوّداً، اسأل، راجع ما سيُرسل بالضبط، وافق، ثم أرسل.",
        ["Hint: add any AI here — API, local model, or a CLI like Claude Code."] = "تلميح: أضف أي ذكاء اصطناعي هنا — API أو نموذج محلي أو أداة مثل Claude Code.",
        ["Hint: everything you applied or analysed; merges and edits can be rolled back."] = "تلميح: كل ما طبّقته أو حلّلته؛ يمكن التراجع عن الدمج والتعديل.",
        ["Hint: this lets Claude Desktop search your DevLens projects through its connectors."] = "تلميح: هذا يخلي Claude Desktop يبحث في مشاريعك عبر الموصلات.",
    };
}

public sealed class LocConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Loc.Dyn(value as string ?? "");
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
