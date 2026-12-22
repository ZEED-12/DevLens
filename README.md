<p align="center"><img src="assets/logo.png" width="110" alt="DevLens logo"></p>
<h1 align="center">DevLens</h1>
<p align="center">Understand any project or program, and build a new one from the parts you like.<br>A free, open-source Windows app that works with your own AI.</p>
<p align="center"><a href="#english">English</a> · <a href="#arabic">العربية</a> · <a href="docs/SKILLS.md">Skills</a> · <a href="docs/ARCHITECTURE.md">How it is built</a></p>

![New project, dark mode](docs/images/new-dark-en.png)

<a id="english"></a>
## What you can do

| | |
|---|---|
| **Join projects** | Pick parts of two or more projects, see the new project as a coloured tree, answer 10 questions, and build it in a new folder. Your originals are never changed. |
| **Read a program** | Open an EXE or DLL. .NET turns into C#. Native programs show functions, calls, strings and who uses what. The program is never run. |
| **Copy a whole program** | One press makes an exact copy that runs, recovers the code, screens, icons and resources of a .NET program, and builds it again from that code. Electron apps give their JavaScript. |
| **See one project** | Choose a project and see its tree and everything about it. Press it for its folder and other options. |
| **Use your own AI** | AI apps that support MCP can connect. If a supported AI command-line app is installed, one press runs it inside DevLens with your own account. |
| **Send the AI less** | The AI gets the few functions it needs instead of whole files. |
| **Stay in control** | Every change an AI writes waits for your approval, with a backup and undo. |

Light and dark mode. English and Arabic.

![Home](docs/images/home-dark-en.png)
![Reverse engineering](docs/images/reverse-dark-en.png)

Light mode:

![Ten questions, light mode](docs/images/new-light-en.png)

## Install

You need Windows 10 or 11 (64-bit) and the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).

1. Download `DevLens-win-x64.zip` from this repository's **Releases** page.
2. Unzip it and open `DevLens.Desktop.exe`.

The app is not code-signed, so Windows may show a warning the first time.

## Connect your AI

Open DevLens and press **Choose the AI** at the top of Home. Pick the one you use, then close that AI app and open it again.

It receives **23 skills and 14 rules** as soon as it connects: reverse engineering, merging, licences, bug hunting, security, tests and more. [Read them, or add your own](docs/SKILLS.md).

## Build from source

You need the .NET 8 SDK.

```
dotnet run --project src/DevLens.Desktop
dotnet test
```

To make the release zip: `powershell -ExecutionPolicy Bypass -File tools/build-release.ps1`

## How much less does the AI read?

Measured on DevLens' own source code, compared with sending the same files whole:

| Task | Fewer tokens |
|---|---|
| Ask a question about the code | 94% on average, 86% in the worst question |
| Read one method | 96% |
| List what is in a file | 94% |
| Search | 99% |

On 27 test questions the right code was shown for 21, and its exact place was given for 26. Small files save less. Your results will differ.

## Limits

- Windows only.
- Native programs (C, C++, Rust…) are copied and explained, not turned back into source. No tool can recover their original source.
- Recovered code has no comments or original local names. Obfuscated programs stay hard to read, and some programs need fixes before they build again.
- Copyright notices and licence checks are kept. Copying a program does not give you the right to share or sell it.
- C# is understood best. Other languages use simpler rules.
- Not every AI app in the list has been tested with DevLens yet.
- AI answers can be wrong. Read a change before you approve it.

## Privacy

DevLens keeps its data on your computer in `%LOCALAPPDATA%\DevLens`. When you use an online AI, the code it asks for goes to that AI's company. Files that look like secrets are not indexed, and known key formats are hidden from answers. Details: [SECURITY.md](SECURITY.md).

Only analyse programs you own or are allowed to study.

---

<a id="arabic"></a>
<div dir="rtl">

## DevLens بالعربي

برنامج ويندوز مجاني ومفتوح المصدر. يفهّمك أي مشروع أو برنامج، ويبني لك مشروعاً جديداً من الأجزاء اللي تعجبك، بمساعدة الذكاء اللي تستخدمه.

- **ادمج المشاريع:** اختر أجزاء من مشروعين أو أكثر، شوف شكل المشروع الجديد كشجرة ملوّنة، جاوب على 10 أسئلة، وينبني في مجلد جديد. مشاريعك الأصلية ما تتغيّر.
- **افهم أي برنامج:** افتح EXE أو DLL. برامج ‎.NET تطلع لك كود C#، والبرامج الثانية تشوف دوالها ونصوصها ومين يستخدم مين. البرنامج ما يشتغل أبداً.
- **انسخ برنامجاً كاملاً:** ضغطة وحدة تعطيك نسخة طبق الأصل تشتغل، وتستخرج كود برنامج ‎.NET وواجهاته وأيقوناته، وتبنيه من جديد من الكود. برامج C++‎ تنتسخ وتنشرح، بس كودها الأصلي ما ينقدر يُسترجع.
- **اربط ذكاءك:** اضغط «اختر الذكاء» في الرئيسية، واختر البرنامج اللي تستخدمه. يستلم 23 مهارة و14 قاعدة أول ما ينربط.
- **القرار لك:** أي تعديل يكتبه الذكاء ينتظر موافقتك، ومعه نسخة احتياطية ورجوع.

**التثبيت:** ثبّت [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)، ونزّل `DevLens-win-x64.zip` من صفحة Releases، وفك الضغط، وافتح `DevLens.Desktop.exe`.

</div>

---

## Contributing

Ideas, bug reports and code are welcome: [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE). Libraries used: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

DevLens is an independent project. It is not affiliated with the makers of any AI app or program it works with.
