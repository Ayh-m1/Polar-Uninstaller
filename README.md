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

- **Deep Uninstaller.** Search, sort, or filter the inventory. Select one or more entries and choose **Deep Uninstall** or **Games Uninstall**. Polar chooses a supported removal route, monitors the outcome, and checks eligible leftovers. Some routes require you to finish in the launcher. **Advanced Deep Removal** is available for eligible incomplete attempts. The live operation window reports the result first: what was removed, what was preserved, and what required checks did not finish, with a stage-by-stage timeline, expandable evidence, the original engine log, a quiet **Coverage** section for checks that do not apply or are not supported, and a **Stop operation** button whenever cancellation is supported. Switch between program cards and rows with the view button; its icon previews the other view.
- **Quick Cleaner.** User Temp and System Temp are selected by default. Prefetch, Recycle Bin, broken shortcuts, and standby RAM are optional. Category choices are saved.
- **Dashboard.** See drive usage, installed program count, space freed, and recent removals. Scan a folder to list its largest files and folders. **Refresh** updates the view, and the last completed scan is restored after a restart. **Clear Cache** resets saved scans, dashboard statistics, and uninstall history after confirmation. It does not delete files listed in the scan results.
- **File Browser.** Navigate with breadcrumbs and history, search and sort the current folder, and calculate folder sizes. Double-click a folder, including AppData, Local, LocalLow, and Roaming, to browse and measure it. Protected items cannot be deleted or recycled. For one selected item, **Open Folder** opens it in Windows File Explorer and **Open File** selects the file there. The right-click menu offers opening items or their location, copying paths, moving to the Recycle Bin, and permanent deletion.
- **Find Duplicate Files.** Open it from the File Browser’s **…** menu. It compares file contents in the chosen folder and its subfolders. **Smart select** marks extra copies and protects one copy per group. Review the selection before cleaning up.
- **Preferences and updates.** Preview and choose from 16 themes in the Appearance gallery. Your theme is always remembered, and the opening screen takes its colors from it. The window also remembers its size, position, and maximized state. **Effects** on Home turns the opening screen, embers, pointer light, and honeycomb background on or off and stays in sync with the title bar star. The update button checks for compatible releases and opens Update Center for an available update. The update alert follows the active theme and shows release notes in the selected language. **What's New** presents each version with rectangular filter tabs that count features, improvements, and fixes; the general category is labeled **Changes** in red.

Use **?** or **F1** outside a text field for shortcut help in File Browser and Duplicate Finder. **Ctrl+F** focuses search. With the results list focused, **Ctrl+A** selects all and **Ctrl+D** or **Esc** clears the selection. **Delete** moves selected items to the Recycle Bin, and **Shift+Delete** requests permanent deletion.

### What's new in v1.1.0

- **New look and navigation.** Tabs along the top replace the sidebar, with a highlight that slides to the open page and **Ctrl+1** to **Ctrl+6** shortcuts. Home shows the Windows drive as a ring that lights up with the space in use, and a drive list under the ring switches between drives.
- **Themes and effects.** Four new themes join the gallery: **Lamplight**, **Obsidian Gold** (the new default), **Oasis**, and **Dawn Sand**. The opening screen, drifting embers, pointer light, and honeycomb background follow the active theme. A labeled **Effects** button on Home and the star in the title bar turn them on or off together. Your theme and window size are remembered between sessions.
- **Deep Uninstaller cards.** Programs open as cards, with a card that grows when opened and the same removal buttons and checks as the row view. The view button shows a list icon while cards are open and a square grid icon while rows are open.
- **Cleaner and operation window.** Quick Cleaner is one list with switches, **Select All** and **Clear All**, and the size of the selection in a ring beside it. The removal window shows the app icon inside a ring that fills as stages finish, and the report sits behind **Show details**, which opens by itself on a warning or error.
- **Feedback and What's New.** **Feedback & Reports** now sends your message directly from the app and keeps it in the box if sending fails. **What's New** labels its general category **Changes** and shows its icon and label in red.
- **Updates and polish.** The update status button is back in the title bar, showing whether a newer compatible release is available and opening Update Center when one is found. Pages, lists, and buttons have short animations that respect the Windows animation setting, and the activity log is a slim collapsible bar at the bottom. The Quarantine window adds item counts, total size, **Open folder**, and **Empty quarantine**.
- **Fixes.** Improved contrast for the Crimson, Purple, and Rose Noir themes. **SHA256SUMS.txt** lists only the published EXE and Setup files, and Steam uninstall edge cases found by the regression suite are fixed.

See [GitHub Releases](https://github.com/Ayh-m1/Polar-Uninstaller/releases) for older versions.

### Download and run

Download the latest C# / WPF release from the [Releases page](https://github.com/Ayh-m1/Polar-Uninstaller/releases):

| File | How to run |
| --- | --- |
| `PolarUninstaller.exe` | Run the standalone portable executable directly. |
| `PolarUninstaller-Setup-v1.1.0.exe` | Run Setup to install. |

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

- **الإزالة العميقة.** ابحث عن البرامج والألعاب ورتّب القائمة وصفِّها. حدّد عنصرًا أو أكثر واختر **الإزالة العميقة** أو **إزالة الألعاب**. يختار البرنامج مسار الإزالة المناسب ويتابع نتيجته ويفحص البقايا المؤهلة. قد تحتاج إلى إكمال بعض عمليات الإزالة داخل مشغّل اللعبة. يظهر خيار **الإزالة العميقة المتقدمة** للمحاولات غير المكتملة التي تدعمه. تعرض نافذة العملية المباشرة النتيجة أولًا: ما أُزيل وما حُفظ والفحوص المطلوبة التي لم تكتمل، مع خط زمني للمراحل وأدلة قابلة للتوسيع وسجل المحرك الأصلي وقسم **التغطية** الهادئ للفحوص التي لا تنطبق أو غير المدعومة وزر **إيقاف العملية** عند دعم الإلغاء. بدّل بين بطاقات البرامج والصفوف بزر العرض؛ وتعرض أيقونته العرض الآخر.
- **التنظيف السريع.** ملفات المستخدم والنظام المؤقتة محددة افتراضيًا. يمكنك أيضًا اختيار ملفات ⁦Prefetch⁩ وسلة المحذوفات والاختصارات المعطلة وذاكرة الاستعداد. يحفظ البرنامج اختياراتك.
- **لوحة المعلومات.** تعرض استخدام الأقراص وعدد البرامج المثبّتة والمساحة المحرّرة وآخر عمليات الإزالة. افحص مجلدًا لعرض أكبر ملفاته ومجلداته. يحدّث زر **تحديث** البيانات، وتُستعاد آخر عملية فحص مكتملة بعد إعادة التشغيل. ويعيد خيار **إزالة الكاش** ضبط الفحوص المحفوظة والإحصاءات وسجل الإزالة بعد التأكيد، من دون حذف الملفات الظاهرة في النتائج.
- **متصفح الملفات.** تنقّل عبر مسار المجلد وسجل الرجوع، وابحث داخل المجلد الحالي ورتّب محتوياته واحسب أحجام المجلدات. انقر نقرًا مزدوجًا على مجلد، بما في ذلك ⁦AppData⁩ و⁦Local⁩ و⁦LocalLow⁩ و⁦Roaming⁩، لتصفّحه وحساب حجمه. لا يمكن حذف العناصر المحمية أو نقلها إلى السلة. عند تحديد عنصر واحد، يفتح **افتح المجلد** المجلد في مستكشف ⁦Windows⁩، ويعرض **افتح الملف** الملف محددًا هناك. من قائمة الزر الأيمن يمكنك فتح العناصر أو مواقعها، ونسخ المسارات، والنقل إلى سلة المحذوفات أو الحذف النهائي.
- **البحث عن الملفات المكررة.** افتحه من قائمة **…** في متصفح الملفات. يقارن محتوى الملفات داخل المجلد المحدد ومجلداته الفرعية. يحدد **التحديد الذكي** النسخ الزائدة ويحمي نسخة واحدة في كل مجموعة. راجع التحديد قبل التنظيف.
- **المظهر والتحديثات.** عاين واختر من بين 16 مظهرًا في معرض المظاهر. يُتذكَّر المظهر الذي تختاره دائمًا، وتأخذ شاشة الافتتاح ألوانها منه. وتحتفظ النافذة أيضًا بحجمها وموضعها وحالة تكبيرها. ويشغّل زر **المؤثرات** في الرئيسية شاشة الافتتاح والجمرات المتطايرة وضوء المؤشر وخلفية قرص العسل أو يوقفها، ويبقى متزامنًا مع نجمة شريط العنوان. يتحقق زر التحديث من الإصدارات المتوافقة، ويفتح مركز التحديث عند توفر إصدار جديد. ويطابق تنبيه التحديث لون المظهر النشط ويعرض ملاحظات الإصدار بلغة التطبيق. وتعرض صفحة **ما الجديد** كل إصدار بتبويبات تصفية مستطيلة تعدّ الميزات والتحسينات والإصلاحات، وتظهر فئة التغييرات العامة بعنوان **تغيير** باللون الأحمر.

تجد مساعدة الاختصارات في متصفح الملفات والبحث عن المكررات عبر زر **?** أو مفتاح ⁦F1⁩ خارج حقول النص. استخدم ⁦Ctrl+F⁩ للانتقال إلى البحث. عندما تكون قائمة النتائج نشطة، يحدد ⁦Ctrl+A⁩ الكل، ويلغي ⁦Ctrl+D⁩ أو ⁦Esc⁩ التحديد. ينقل ⁦Delete⁩ العناصر المحددة إلى السلة، ويطلب ⁦Shift+Delete⁩ حذفها نهائيًا.

### ما الجديد في ⁦v1.1.0⁩

- **مظهر جديد وتنقّل محدّث.** حلت التبويبات العلوية محل الشريط الجانبي، مع إضاءة تنتقل إلى الصفحة المفتوحة واختصارات ⁦Ctrl+1⁩ إلى ⁦Ctrl+6⁩. وتعرض الرئيسية قرص ⁦Windows⁩ على شكل حلقة تضيء بحسب المساحة المستخدمة، مع قائمة أقراص أسفلها للتبديل بينها.
- **مظاهر ومؤثرات.** انضمت أربعة مظاهر جديدة إلى المعرض: **Lamplight** و**Obsidian Gold** (الافتراضي الجديد) و**Oasis** و**Dawn Sand**. وتتبع شاشة الافتتاح والجمرات المتطايرة وضوء المؤشر وخلفية قرص العسل المظهر النشط. ويشغّل زر **المؤثرات** في الرئيسية ونجمة شريط العنوان هذه المؤثرات أو يوقفانها معًا. ويُتذكَّر المظهر وحجم النافذة بين الجلسات.
- **بطاقات الإزالة العميقة.** تُعرض البرامج كبطاقات، وتتوسّع البطاقة عند فتحها مع أزرار الإزالة والفحوص نفسها في عرض الصفوف. ويعرض زر العرض أيقونة قائمة عندما تكون البطاقات مفتوحة، وأيقونة شبكة مربعة عندما تكون الصفوف مفتوحة.
- **التنظيف ونافذة العملية.** أصبح التنظيف السريع قائمة واحدة بمفاتيح وأزرار **تحديد الكل** و**مسح الكل**، مع حجم التحديد في حلقة بجانبها. وتعرض نافذة الإزالة أيقونة البرنامج داخل حلقة تمتلئ مع انتهاء المراحل، ويظهر التقرير خلف زر **إظهار التفاصيل** الذي يُفتح تلقائيًا عند وجود تحذير أو خطأ.
- **الملاحظات وما الجديد.** يرسل **الملاحظات والبلاغات** رسالتك مباشرة من البرنامج ويحتفظ بها في المربع إذا فشل الإرسال. وتعرض صفحة **ما الجديد** فئتها العامة بعنوان **تغيير** وأيقونتها ونصها باللون الأحمر.
- **التحديثات والتحسينات.** عاد زر حالة التحديث إلى شريط العنوان، ويعرض توفر إصدار متوافق أحدث ويفتح مركز التحديث عند العثور عليه. وللصفحات والقوائم والأزرار حركات قصيرة تحترم إعداد الحركات في ⁦Windows⁩، وسجل النشاط شريط رفيع قابل للطي أسفل النافذة. وتضيف نافذة الحجر عدّ العناصر والحجم الإجمالي وزرّي **فتح المجلد** و**إفراغ الحجر**.
- **إصلاحات.** تحسّن تباين مظاهر ⁦Crimson⁩ و⁦Purple⁩ و⁦Rose Noir⁩. ويسرد **SHA256SUMS.txt** ملفي ⁦EXE⁩ و⁦Setup⁩ المنشورين فقط، وأُصلحت حالات حافة إزالة ⁦Steam⁩ التي كشفتها اختبارات الانحدار.

راجع [إصدارات GitHub](https://github.com/Ayh-m1/Polar-Uninstaller/releases) للاطلاع على الإصدارات السابقة.

### التحميل والتشغيل

نزّل أحدث إصدار ⁦C# / WPF⁩ من [صفحة الإصدارات](https://github.com/Ayh-m1/Polar-Uninstaller/releases):

- ⁦`PolarUninstaller.exe`⁩ — ملف تنفيذي محمول ومستقل، شغّله مباشرة.
- ⁦`PolarUninstaller-Setup-v1.1.0.exe`⁩ — شغّله لتثبيت البرنامج.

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
