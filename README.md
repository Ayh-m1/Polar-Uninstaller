<p align="center">
  <img src="PU_512.png" width="112" alt="Polar Uninstaller logo">
</p>

# Polar Uninstaller

[English](#english) · [العربية](#العربية)

## English

### Overview

Polar Uninstaller is a C# / WPF utility for 64-bit Windows 10 and 11. It removes apps and games, cleans temporary files, analyzes storage, and manages files. The interface supports English and Arabic, including right-to-left layout.

![Polar Uninstaller Home](docs/screenshots/home.png)

### Using Polar Uninstaller

- **Deep Uninstaller.** Search, sort, or filter the inventory. Select one or more entries and choose **Deep Uninstall** or **Games Uninstall**. Polar chooses a supported removal route, monitors the outcome, and checks eligible leftovers. Some routes require you to finish in the launcher. **Advanced Deep Removal** is available for eligible incomplete attempts. The live operation window reports the result first: what was removed, what was preserved, and what was not checked, with a stage-by-stage timeline, expandable evidence, the original engine log, and a **Stop operation** button whenever cancellation is supported.
- **Quick Cleaner.** User Temp and System Temp are selected by default. Prefetch, Recycle Bin, broken shortcuts, and standby RAM are optional. Category choices are saved.
- **Dashboard.** See drive usage, installed program count, space freed, and recent removals. Scan a folder to list its largest files and folders. **Refresh** updates the view, and the last completed scan is restored after a restart. **Clear Cache** resets saved scans, dashboard statistics, and uninstall history after confirmation. It does not delete files listed in the scan results.
- **File Browser.** Navigate with breadcrumbs and history, search and sort the current folder, and calculate folder sizes. Double-click a folder, including AppData, Local, LocalLow, and Roaming, to browse and measure it. Protected items cannot be deleted or recycled. For one selected item, **Open Folder** opens it in Windows File Explorer and **Open File** selects the file there. The right-click menu offers opening items or their location, copying paths, moving to the Recycle Bin, and permanent deletion.
- **Find Duplicate Files.** Open it from the File Browser’s **…** menu. It compares file contents in the chosen folder and its subfolders. **Smart select** marks extra copies and protects one copy per group. Review the selection before cleaning up.
- **Preferences and updates.** Preview and choose from 12 themes in the Appearance gallery. The update button checks for compatible releases and opens Update Center for an available update. The update alert follows the active theme and shows release notes in the selected language. **What's New** presents each version with rectangular filter tabs that count features, improvements, and fixes.

Use **?** or **F1** outside a text field for shortcut help in File Browser and Duplicate Finder. **Ctrl+F** focuses search. With the results list focused, **Ctrl+A** selects all and **Ctrl+D** or **Esc** clears the selection. **Delete** moves selected items to the Recycle Bin, and **Shift+Delete** requests permanent deletion.

### What's new in v1.0.158

- **Microsoft Store and Xbox support.** Store games such as Roblox and osu! are discovered and removed through Windows package management. Package identity, manifest, and install folder are re-validated, running Store apps are closed automatically, and package registration is confirmed gone before reporting success. Shared Xbox/Store components and personal saves are preserved.
- **Launcher discovery and verified removal.** Games from Epic, Ubisoft, Rockstar, Battle.net, Riot, EA, and GOG are discovered from verified registry records, manifests, and installer metadata, including newer install locations. Multiple Microsoft Store packages for the same product are grouped and removed together.
- **Result-first Deep Uninstall report.** The live operation window now shows what was removed, what was preserved, and what was not checked, with a stage-by-stage timeline, expandable evidence, the original engine log for every check, and a **Stop operation** button whenever cancellation is supported.
- **Refreshed What's New page.** Release notes now have a clearer version header, rectangular filter tabs that show how many changes each category holds, and consistent cards for features, improvements, and fixes.
- **Arabic and language fixes.** Switching the interface language updates an open Removal operation window, including a finished report. Status icons keep their correct orientation in Arabic, and the program card mirrors the English layout with a clear gap from the text.

See [GitHub Releases](https://github.com/Ayh-m1/Polar-Uninstaller/releases) for older versions.

### Download and run

Download the latest C# / WPF release from the [Releases page](https://github.com/Ayh-m1/Polar-Uninstaller/releases):

| File | How to run |
| --- | --- |
| `PolarUninstaller.exe` | Run the standalone portable executable directly. |
| `PolarUninstaller-Setup-v1.0.158.exe` | Run Setup to install. |

The app includes the required runtime and asks for administrator permission, so Windows shows a User Account Control prompt. Releases are not code-signed yet, so Windows SmartScreen may warn you the first time you run a file. Verify your download first. Older Python releases are separate builds.

To verify a download, run `Get-FileHash -Algorithm SHA256 -LiteralPath '.\PolarUninstaller.exe'` in PowerShell (use the name of the file you downloaded) and compare the result with the matching entry in `SHA256SUMS.txt` from the same release.

### Safety and limitations

- Back up important data and review selected files, folders, shortcuts, and Registry entries before deletion. Prefer the Recycle Bin to permanent deletion.
- A matching name or publisher does not prove ownership, and identical contents do not make a backup disposable. Avoid removing shared game libraries, Windows components, drivers, and security software.
- A closed uninstaller or incomplete scan does not establish that removal succeeded. Review the outcome in the Activity Log.

### Credits

**Developer:** [Polar](https://github.com/Ayh-m1).

**Special thanks to [MobV2](https://github.com/MobV2), lead beta tester,** for extensive testing and detailed feedback that helped improve Polar Uninstaller.

**License:** [MIT](LICENSE).

### Links

[Report an issue](https://github.com/Ayh-m1/Polar-Uninstaller/issues) · [Support](https://polarwolves.com/supportus/p1682342912) · [Discord](https://discord.gg/plr)

### Code signing policy

The project is applying for free code signing through SignPath. If approved, official releases will be signed through SignPath.io with a certificate issued to SignPath Foundation. Ayh-m1 is the author, maintainer, reviewer, and signing approver.

### Privacy Policy

Removal, cleanup, file browsing, and storage analysis run locally. Settings, activity counters, and diagnostics are stored on the device. Update checks and downloads contact GitHub, which may receive standard connection information. **Feedback & Reports** sends the selected category, message, and app version to the feedback service when you choose **Send**. [Privacy policy](PRIVACY.md)

### Build and Signing Process

Use Windows x64, the .NET 9 SDK, and PowerShell. From the repository root:

```powershell
cd .\Polar-Uninstaller-WPF
dotnet restore .\PolarUninstallerWpf.csproj -p:PublishProfile=WindowsSingleFile
.\Build-SingleFile.ps1
```

The standalone output is `Build/SingleFile/PolarUninstaller.exe`. Setup is built with NSIS using `Installer-NSIS/PolarUninstaller.nsi`.

GitHub Actions builds and checks the Windows EXE and Setup, then uploads both with their checksums. Signing requests require manual approval if the SignPath application is approved.

---

## العربية

### نظرة عامة

أداة لإزالة البرامج والألعاب، وتنظيف الملفات المؤقتة، وتحليل مساحة التخزين، وإدارة الملفات. تعمل على ويندوز ⁦10⁩ و⁦11⁩ بمعمارية ⁦x64⁩، ومبنية باستخدام ⁦C#⁩ و⁦WPF⁩. تدعم الإنجليزية والعربية، مع عرض الواجهة العربية من اليمين إلى اليسار.

![الصفحة الرئيسية](docs/screenshots/home.png)

### استخدام البرنامج

- **الإزالة العميقة.** ابحث عن البرامج والألعاب ورتّب القائمة وصفِّها. حدّد عنصرًا أو أكثر واختر **الإزالة العميقة** أو **إزالة الألعاب**. يختار البرنامج مسار الإزالة المناسب ويتابع نتيجته ويفحص البقايا المؤهلة. قد تحتاج إلى إكمال بعض عمليات الإزالة داخل مشغّل اللعبة. يظهر خيار **الإزالة العميقة المتقدمة** للمحاولات غير المكتملة التي تدعمه. تعرض نافذة العملية المباشرة النتيجة أولًا: ما أُزيل وما حُفظ وما لم يُفحص، مع خط زمني للمراحل وأدلة قابلة للتوسيع وسجل المحرك الأصلي وزر **إيقاف العملية** عند دعم الإلغاء.
- **التنظيف السريع.** ملفات المستخدم والنظام المؤقتة محددة افتراضيًا. يمكنك أيضًا اختيار ملفات ⁦Prefetch⁩ وسلة المحذوفات والاختصارات المعطلة وذاكرة الاستعداد. يحفظ البرنامج اختياراتك.
- **لوحة المعلومات.** تعرض استخدام الأقراص وعدد البرامج المثبّتة والمساحة المحرّرة وآخر عمليات الإزالة. افحص مجلدًا لعرض أكبر ملفاته ومجلداته. يحدّث زر **تحديث** البيانات، وتُستعاد آخر عملية فحص مكتملة بعد إعادة التشغيل. ويعيد خيار **إزالة الكاش** ضبط الفحوص المحفوظة والإحصاءات وسجل الإزالة بعد التأكيد، من دون حذف الملفات الظاهرة في النتائج.
- **متصفح الملفات.** تنقّل عبر مسار المجلد وسجل الرجوع، وابحث داخل المجلد الحالي ورتّب محتوياته واحسب أحجام المجلدات. انقر نقرًا مزدوجًا على مجلد، بما في ذلك ⁦AppData⁩ و⁦Local⁩ و⁦LocalLow⁩ و⁦Roaming⁩، لتصفّحه وحساب حجمه. لا يمكن حذف العناصر المحمية أو نقلها إلى السلة. عند تحديد عنصر واحد، يفتح **افتح المجلد** المجلد في مستكشف ⁦Windows⁩، ويعرض **افتح الملف** الملف محددًا هناك. من قائمة الزر الأيمن يمكنك فتح العناصر أو مواقعها، ونسخ المسارات، والنقل إلى سلة المحذوفات أو الحذف النهائي.
- **البحث عن الملفات المكررة.** افتحه من قائمة **…** في متصفح الملفات. يقارن محتوى الملفات داخل المجلد المحدد ومجلداته الفرعية. يحدد **التحديد الذكي** النسخ الزائدة ويحمي نسخة واحدة في كل مجموعة. راجع التحديد قبل التنظيف.
- **المظهر والتحديثات.** عاين واختر من بين 12 مظهرًا في معرض المظاهر. يتحقق زر التحديث من الإصدارات المتوافقة، ويفتح مركز التحديث عند توفر إصدار جديد. ويطابق تنبيه التحديث لون المظهر النشط ويعرض ملاحظات الإصدار بلغة التطبيق. وتعرض صفحة **ما الجديد** كل إصدار بتبويبات تصفية مستطيلة تعدّ الميزات والتحسينات والإصلاحات.

تجد مساعدة الاختصارات في متصفح الملفات والبحث عن المكررات عبر زر **?** أو مفتاح ⁦F1⁩ خارج حقول النص. استخدم ⁦Ctrl+F⁩ للانتقال إلى البحث. عندما تكون قائمة النتائج نشطة، يحدد ⁦Ctrl+A⁩ الكل، ويلغي ⁦Ctrl+D⁩ أو ⁦Esc⁩ التحديد. ينقل ⁦Delete⁩ العناصر المحددة إلى السلة، ويطلب ⁦Shift+Delete⁩ حذفها نهائيًا.

### ما الجديد في ⁦v1.0.158⁩

- **دعم ⁦Microsoft Store⁩ و⁦Xbox⁩.** تظهر ألعاب المتجر مثل ⁦Roblox⁩ و⁦osu!⁩ وتُزال عبر إدارة حزم ⁦Windows⁩. يُعاد التحقق من هوية الحزمة وبيانها ومجلد تثبيتها، وتُغلق تطبيقات المتجر قيد التشغيل تلقائيًا، ويُتأكد من زوال تسجيل الحزمة قبل إعلان النجاح. تُحفظ مكوّنات ⁦Xbox⁩ و⁦Store⁩ المشتركة وملفات الحفظ الشخصية.
- **اكتشاف المشغّلات والإزالة المتحقق منها.** تُكتشف ألعاب ⁦Epic⁩ و⁦Ubisoft⁩ و⁦Rockstar⁩ و⁦Battle.net⁩ و⁦Riot⁩ و⁦EA⁩ و⁦GOG⁩ من سجلات تسجيل موثوقة وبيانات المثبّت الوصفية، بما في ذلك مواقع التثبيت الجديدة. وتُجمع حزم ⁦Microsoft Store⁩ المتعددة للمنتج نفسه وتُزال معًا.
- **تقرير الإزالة العميقة يبدأ بالنتيجة.** تعرض نافذة العملية المباشرة الآن ما أُزيل وما حُفظ وما لم يُفحص، مع خط زمني للمراحل وأدلة قابلة للتوسيع وسجل المحرك الأصلي لكل فحص وزر **إيقاف العملية** عند دعم الإلغاء.
- **صفحة «ما الجديد» بتصميم محدث.** رأس إصدار أوضح، وتبويبات تصفية مستطيلة تعرض عدد التغييرات في كل فئة، وبطاقات متسقة للميزات والتحسينات والإصلاحات.
- **إصلاحات العربية واللغة.** يؤدي تبديل لغة الواجهة إلى تحديث نافذة عملية الإزالة المفتوحة، بما في ذلك التقرير المكتمل. وتحافظ أيقونات الحالة على اتجاهها الصحيح في العربية، وتأخذ بطاقة البرنامج الترتيب المطابق للإنجليزية مع مسافة واضحة عن النص.

راجع [إصدارات GitHub](https://github.com/Ayh-m1/Polar-Uninstaller/releases) للاطلاع على الإصدارات السابقة.

### التحميل والتشغيل

نزّل أحدث إصدار ⁦C# / WPF⁩ من [صفحة الإصدارات](https://github.com/Ayh-m1/Polar-Uninstaller/releases):

- ⁦`PolarUninstaller.exe`⁩ — ملف تنفيذي محمول ومستقل، شغّله مباشرة.
- ⁦`PolarUninstaller-Setup-v1.0.158.exe`⁩ — شغّله لتثبيت البرنامج.

يتضمن البرنامج بيئة التشغيل المطلوبة، ويطلب صلاحيات المسؤول، لذلك ستظهر نافذة التحكم بحساب المستخدم (⁦UAC⁩). الإصدارات غير موقّعة رقميًا بعد، فقد يعرض ⁦Windows SmartScreen⁩ تحذيرًا عند أول تشغيل، فتحقق من الملف قبل تشغيله. إصدارات ⁦Python⁩ القديمة منفصلة عن هذه النسخة.

للتحقق من التنزيل، نفّذ في ⁦PowerShell⁩ الأمر ⁦`Get-FileHash -Algorithm SHA256 -LiteralPath '.\PolarUninstaller.exe'`⁩ مع اسم الملف الذي نزّلته، ثم قارن البصمة بالسطر المطابق في ملف ⁦`SHA256SUMS.txt`⁩ من نفس الإصدار.

### الأمان والقيود

- انسخ بياناتك المهمة احتياطيًا وراجع الملفات والمجلدات والاختصارات ومفاتيح ⁦Registry⁩ قبل الحذف. استخدم سلة المحذوفات متى أمكن.
- تطابق اسم البرنامج أو الناشر لا يكفي لإثبات ملكية الملفات، وتطابق المحتوى لا يعني أن النسخة الاحتياطية غير لازمة. تجنّب إزالة مكتبات الألعاب المشتركة ومكونات ويندوز وبرامج التشغيل والحماية.
- إغلاق مزيل التثبيت أو انتهاء فحص غير مكتمل لا يثبت نجاح الإزالة. راجع النتيجة في سجل النشاط.

### الشكر والتقدير

**المطوّر:** [Polar](https://github.com/Ayh-m1).

**شكر خاص لـ [MobV2](https://github.com/MobV2)، المختبر الرئيسي للبرنامج،** على تجربته الواسعة وملاحظاته المفصلة التي ساعدت في تحسين Polar Uninstaller.

**الترخيص:** [MIT](LICENSE).

### روابط

[الإبلاغ عن مشكلة](https://github.com/Ayh-m1/Polar-Uninstaller/issues) · [الدعم](https://polarwolves.com/supportus/p1682342912) · [Discord](https://discord.gg/plr)

### سياسة التوقيع الرقمي

يتقدّم المشروع للحصول على خدمة التوقيع المجانية من ⁦SignPath⁩. إذا قُبل الطلب، ستُوقّع الإصدارات الرسمية عبر ⁦SignPath.io⁩ بشهادة صادرة إلى ⁦SignPath Foundation⁩. يتولى ⁦Ayh-m1⁩ تطوير المشروع ومراجعته والموافقة على طلبات توقيعه.

### سياسة الخصوصية

تتم الإزالة والتنظيف وتصفح الملفات وتحليل التخزين على جهازك. وتُحفظ الإعدادات وعدادات النشاط وبيانات التشخيص محليًا. يتصل البرنامج بـ ⁦GitHub⁩ للتحقق من التحديثات وتنزيلها، وقد يتلقى الموقع بيانات الاتصال المعتادة. عند الضغط على **إرسال** في نافذة الملاحظات والبلاغات، تُرسل فئة البلاغ ونصه وإصدار البرنامج إلى خدمة الملاحظات. [سياسة الخصوصية](PRIVACY.md)

### البناء والتوقيع

تحتاج إلى ويندوز ⁦x64⁩ و⁦.NET 9 SDK⁩ و⁦PowerShell⁩. شغّل الأوامر من جذر المستودع:

```powershell
cd .\Polar-Uninstaller-WPF
dotnet restore .\PolarUninstallerWpf.csproj -p:PublishProfile=WindowsSingleFile
.\Build-SingleFile.ps1
```

ينتج الملف المستقل في ⁦`Build/SingleFile/PolarUninstaller.exe`⁩. يُبنى برنامج التثبيت باستخدام ⁦NSIS⁩ وملف ⁦`Installer-NSIS/PolarUninstaller.nsi`⁩.

يبني ⁦GitHub Actions⁩ الملف التنفيذي والمثبّت ويتحقق منهما، ثم يرفعهما مع بصماتهما ضمن مخرجات البناء. إذا قُبل طلب ⁦SignPath⁩، فستتطلب طلبات التوقيع موافقة يدوية.
