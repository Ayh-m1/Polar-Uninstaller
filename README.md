<p align="center">
  <img src="PU_512.png" width="112" alt="Polar Uninstaller logo">
</p>

# Polar Uninstaller

[English](#english) · [العربية](#العربية)

<p align="center">
  <a href="https://github.com/Ayh-m1/Polar-Uninstaller/releases/latest"><img src="https://img.shields.io/github/v/release/Ayh-m1/Polar-Uninstaller?label=latest&color=d4a437" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-2b6cb0" alt="Windows 10 and 11 x64">
  <img src="https://img.shields.io/badge/built%20with-Tauri%202%20%C2%B7%20Rust%20%C2%B7%20React-d4a437" alt="Built with Tauri 2, Rust and React">
</p>

## Screenshots · لقطات الشاشة

| English | العربية |
| :---: | :---: |
| ![Polar Uninstaller home screen in English](docs/screenshots/home-en.jpg) | ![واجهة Polar Uninstaller الرئيسية بالعربية](docs/screenshots/home-ar.jpg) |

## English

### Overview

Polar Uninstaller is a fast native Windows utility for 64-bit Windows 10 and 11, built with **Tauri 2**, **Rust**, and **React / TypeScript**. It removes apps and games together with their leftovers, cleans temporary files, analyzes storage, and manages files. The interface supports English and Arabic with a full right-to-left layout, 16 themes, and optional visual effects.

**v1.2.2** is the current release. It is the modern replacement for the older C# / WPF edition: it keeps the same pages and tools, starts faster, and downloads in a fraction of the size. Updating from an older WPF version automatically completes the switch to the new Setup installer and removes leftover files and shortcuts from older versions.

### Using Polar Uninstaller

- **Deep Uninstaller.** Search, sort, or filter the inventory of Windows programs, Microsoft Store apps, Steam games, and Epic Games titles. Select one or more entries and choose **Deep Uninstall** or **Games Uninstall** for batch removal. Polar picks a supported removal route, monitors the outcome, and checks eligible leftovers such as files, folders, Registry entries, and Start menu or desktop shortcuts, including desktops redirected to OneDrive. Leftover files can be moved to **Polar Quarantine** and restored later. If a removal finishes with unfinished checks, **Re-run checks** closes blocking processes and safely retries the unfinished steps. Every removal saves the program's real logo before its files are deleted.
- **Quick Cleaner.** User Temp and System Temp are selected by default. Prefetch, Recycle Bin, broken shortcuts, and standby RAM are optional. Category choices are saved, and emptying the Recycle Bin asks for confirmation.
- **Dashboard.** See drive usage, installed program count, space freed, and recent removals. Recent Uninstalls shows a real detected size and the real logo for each removed program or game, recovering missing sizes and logos for older entries when possible. Scan a folder to list its largest files and folders; **Refresh** updates the view, and the last completed scan is restored after a restart. **Clear Cache** resets saved scans, dashboard statistics, and uninstall history after confirmation without deleting scanned files.
- **File Browser and Duplicate Finder.** Navigate with breadcrumbs and history, search and sort the current folder, and calculate folder sizes, including AppData, Local, LocalLow, and Roaming. Protected items cannot be deleted or recycled. For one selected item, **Open Folder** opens it in File Explorer and **Open File** selects the file there; the right-click menu can open items or their location, copy paths, move items to the Recycle Bin, or delete them permanently. Open **Find Duplicate Files** from the **…** menu to compare file contents in the chosen folder and its subfolders; **Smart select** marks extra copies and protects one copy per group so you can review before cleaning up.
- **Appearance and updates.** Preview and choose from 16 themes in the Appearance gallery. Your theme is always remembered, the opening screen takes its colors from it, and the window remembers its size, position, and maximized state. **Effects** on Home turns the opening screen, embers, pointer light, and honeycomb background on or off and stays in sync with the title bar star. The update button checks for compatible releases and opens **Update Center**; the update alert follows the active theme and shows release notes in the selected language. Downloads and updates are verified with SHA-256. **What's New** presents each version with filter tabs that count features, improvements, and fixes.

Use **?** or **F1** outside a text field for shortcut help in File Browser and Duplicate Finder. **Ctrl+F** focuses search. With the results list focused, **Ctrl+A** selects all and **Ctrl+D** or **Esc** clears the selection. **Delete** moves selected items to the Recycle Bin, and **Shift+Delete** requests permanent deletion.

### What's new in v1.2.2

- **Real logos for every program and game.** Recent Uninstalls now saves the real logo before removal in a persistent icon cache, and recovers missing logos for older history entries from Steam artwork, remaining shortcuts, or a matching downloaded installer instead of showing a question mark. Existing entries such as Discord Canary recover their logos automatically.
- **Better recovery and fallbacks.** Deep Uninstaller now also reads Epic Games launch executables as an icon source, and any old history entry whose original logo can no longer be found shows the initial letter of its name instead of a question mark.
- **Also in the 1.2 series:** v1.2.1 improved logo capture and fixed OneDrive-redirected desktop shortcut cleanup, and v1.2.0 introduced the native Tauri app shell, the per-machine Setup installer, automatic migration from the WPF edition, SHA-256 update verification, and the hardened locked-down build.

See [GitHub Releases](https://github.com/Ayh-m1/Polar-Uninstaller/releases) for full notes and older versions.

### Download and run

Download the latest release from the [Releases page](https://github.com/Ayh-m1/Polar-Uninstaller/releases):

| File | How to run |
| --- | --- |
| `PolarUninstaller.exe` | Run the standalone portable executable directly. |
| `PolarUninstaller-Setup-v1.2.2.exe` | Run Setup to install for all users in Program Files and add Start menu and desktop shortcuts. |

The app asks for administrator permission, so Windows shows a User Account Control prompt. Setup installs the Microsoft Edge WebView2 runtime if it is missing; the standalone executable uses the WebView2 runtime already available on Windows 10 and 11. Releases are not code-signed yet, so Windows SmartScreen may warn you the first time you run a file. Verify your download first.

To verify a download, run `Get-FileHash -Algorithm SHA256 -LiteralPath '.\PolarUninstaller.exe'` in PowerShell (use the name of the file you downloaded) and compare the result with the matching entry in `SHA256SUMS.txt` from the same release.

### Safety and limitations

- Back up important data and review selected files, folders, shortcuts, and Registry entries before deletion. Prefer the Recycle Bin to permanent deletion.
- A matching name or publisher does not prove ownership, and identical contents do not make a backup disposable. Avoid removing shared game libraries, Windows components, drivers, and security software.
- A closed uninstaller or incomplete scan does not establish that removal succeeded. Review the outcome in the Activity Log.
- Recent Uninstalls recovers a removed program's logo from the best available source. If the app was removed before v1.2.1 and no cached artwork, shortcut, or installer remains, only the initial letter can be shown.

### Credits

**Developer:** [Polar](https://github.com/Ayh-m1).

**Special thanks to [MobV2](https://github.com/MobV2), lead beta tester,** for extensive testing and detailed feedback that helped improve Polar Uninstaller.

**License:** [MIT](LICENSE).

### Links

[Report an issue](https://github.com/Ayh-m1/Polar-Uninstaller/issues) · [Support](https://polarwolves.com/supportus/p1682342912) · [Discord](https://discord.gg/plr)

### Code signing policy

The project is applying for free code signing through SignPath. If approved, official releases will be signed through SignPath.io with a certificate issued to SignPath Foundation. Ayh-m1 is the author, maintainer, reviewer, and signing approver.

### Privacy Policy

Removal, cleanup, file browsing, and storage analysis run locally. Settings, activity counters, diagnostics, uninstall history, and the icon cache are stored on the device. Update checks and downloads contact GitHub, which may receive standard connection information. **Feedback & Reports** sends the selected category, message, and app version to the feedback service when you choose **Send**. [Privacy policy](PRIVACY.md)

### Build and Signing Process

Use Windows x64, Node.js 20 or newer, the Rust stable MSVC toolchain, and NSIS. From the repository root:

```powershell
npm ci
npm run tauri build -- --bundles nsis
```

The standalone output is `src-tauri/target/release/PolarUninstaller.exe`, and Setup is produced at `src-tauri/target/release/bundle/nsis/Polar Uninstaller_<version>_x64-setup.exe`. The version is kept in sync in `package.json`, `src-tauri/Cargo.toml`, and `src-tauri/tauri.conf.json`.

GitHub Actions builds and checks the Windows EXE and Setup, then uploads both with `SHA256SUMS.txt`. Signing requests require manual approval if the SignPath application is approved. The older WPF edition (v1.1.3 and earlier) is kept in `Polar-Uninstaller-WPF/` for reference and is not the current release.

---

## العربية

### نظرة عامة

Polar Uninstaller أداة سريعة أصلية لنظام Windows بمعمارية 64 بت، تعمل على Windows 10 و11، ومبنية باستخدام **Tauri 2** و**Rust** و**React / TypeScript**. تزيل البرامج والألعاب مع بقاياها، وتنظّف الملفات المؤقتة، وتحلّل مساحة التخزين، وتدير الملفات. تدعم الواجهة اللغتين الإنجليزية والعربية مع تخطيط كامل من اليمين إلى اليسار، و16 مظهرًا، ومؤثرات بصرية اختيارية.

الإصدار **v1.2.2** هو الإصدار الحالي، وهو البديل الحديث لإصدار C# / WPF القديم: يحافظ على الصفحات والأدوات نفسها، ويبدأ أسرع، وحجم تنزيله أصغر بكثير. وعند التحديث من إصدار WPF قديم يكتمل التحويل تلقائيًا إلى مثبّت Setup الجديد وتُحذف الملفات والاختصارات المتبقية من الإصدارات الأقدم.

### استخدام البرنامج

- **الإزالة العميقة.** ابحث عن البرامج في قائمة برامج Windows وتطبيقات Microsoft Store وألعاب Steam وEpic Games ورتّبها وصفِّها. حدّد عنصرًا أو أكثر واختر **الإزالة العميقة** أو **إزالة الألعاب** للإزالة دفعة واحدة. يختار البرنامج مسار الإزالة المناسب، ويتابع النتيجة، ويفحص البقايا المؤهلة مثل الملفات والمجلدات ومفاتيح Registry واختصارات قائمة ابدأ وسطح المكتب، بما في ذلك سطح المكتب المحوّل إلى OneDrive. ويمكن نقل الملفات المتبقية إلى **حجر Polar (Polar Quarantine)** واستعادتها لاحقًا. وإذا انتهت الإزالة بفحوص غير مكتملة، فإن **إعادة تشغيل الفحوص** تُغلق العمليات المعيقة وتعيد المحاولة الآمنة للخطوات غير المكتملة. وتحفظ كل عملية إزالة الشعار الحقيقي للبرنامج قبل حذف ملفاته.
- **التنظيف السريع.** ملفات المستخدم المؤقتة وملفات النظام المؤقتة محددة افتراضيًا، ويمكن اختيار Prefetch وسلة المحذوفات والاختصارات المعطلة وذاكرة الاستعداد. تُحفظ اختيارات الفئات، ويطلب تفريغ سلة المحذوفات تأكيدًا.
- **لوحة المعلومات.** تعرض استخدام الأقراص وعدد البرامج المثبتة والمساحة المحرّرة وآخر عمليات الإزالة. وتعرض «آخر عمليات الإزالة» الحجم الحقيقي المكتشف والشعار الحقيقي لكل برنامج أو لعبة مُزالة، مع استعادة الأحجام والشعارات المفقودة للسجلات القديمة متى أمكن. افحص مجلدًا لعرض أكبر ملفاته ومجلداته؛ ويحدّث زر **تحديث** البيانات، وتُستعاد آخر عملية فحص مكتملة بعد إعادة التشغيل. ويعيد **إزالة الكاش** ضبط الفحوص المحفوظة وإحصاءات اللوحة وسجل الإزالة بعد التأكيد من دون حذف الملفات المفحوصة.
- **متصفح الملفات والبحث عن المكررات.** تنقّل عبر مسار المجلد وسجل الرجوع، وابحث داخل المجلد الحالي ورتّب محتوياته واحسب أحجام المجلدات، بما في ذلك AppData وLocal وLocalLow وRoaming. لا يمكن حذف العناصر المحمية أو نقلها إلى سلة المحذوفات. وعند تحديد عنصر واحد يفتح **افتح المجلد** موقعه في مستكشف الملفات، ويعرض **افتح الملف** الملف محددًا هناك؛ وتتيح قائمة الزر الأيمن فتح العناصر أو مواقعها ونسخ المسارات والنقل إلى سلة المحذوفات أو الحذف النهائي. افتح **البحث عن الملفات المكررة** من قائمة **…** لمقارنة محتوى الملفات في المجلد المحدد ومجلداته الفرعية؛ ويحدد **التحديد الذكي** النسخ الزائدة ويحمي نسخة واحدة في كل مجموعة لتراجع التحديد قبل التنظيف.
- **المظهر والتحديثات.** عاين واختر من بين 16 مظهرًا في معرض المظاهر. يُحفظ المظهر دائمًا، وتأخذ شاشة الافتتاح ألوانها منه، وتحتفظ النافذة بحجمها وموضعها وحالة تكبيرها. ويشغّل زر **المؤثرات** في الرئيسية شاشة الافتتاح والجمرات وضوء المؤشر وخلفية قرص العسل أو يوقفها، ويبقى متزامنًا مع نجمة شريط العنوان. يتحقق زر التحديث من الإصدارات المتوافقة ويفتح **مركز التحديث**، ويتبع تنبيه التحديث لون المظهر النشط ويعرض ملاحظات الإصدار باللغة المختارة. ويتم التحقق من التنزيلات والتحديثات عبر SHA-256. وتعرض صفحة **ما الجديد** كل إصدار بتبويبات تصفية تعدّ الميزات والتحسينات والإصلاحات.

تجد مساعدة الاختصارات في متصفح الملفات والبحث عن المكررات عبر زر **?** أو مفتاح F1 خارج حقول النص. استخدم Ctrl+F للانتقال إلى البحث. وعندما تكون قائمة النتائج نشطة، يحدد Ctrl+A الكل، ويلغي Ctrl+D أو Esc التحديد. وينقل Delete العناصر المحددة إلى سلة المحذوفات، ويطلب Shift+Delete حذفها نهائيًا.

### ما الجديد في v1.2.2

- **شعارات حقيقية لكل برنامج ولعبة.** يحفظ «آخر عمليات الإزالة» الآن الشعار الحقيقي قبل الإزالة في ذاكرة أيقونات دائمة، ويستعيد الشعارات المفقودة للسجلات القديمة من رسومات Steam أو الاختصارات المتبقية أو ملف التثبيت المطابق الموجود في التنزيلات بدل إظهار علامة استفهام. وتستعيد السجلات الموجودة مثل Discord Canary شعاراتها تلقائيًا.
- **استعادة وخيارات بديلة أفضل.** تقرأ الإزالة العميقة الآن أيضًا الملف التنفيذي لتصدير ألعاب Epic Games كمصدر للأيقونة، وأي سجل قديم لا يمكن العثور على شعاره الأصلي يعرض الحرف الأول من اسمه بدل علامة الاستفهام.
- **وفي سلسلة 1.2 أيضًا:** حسّن الإصدار v1.2.1 التقاط الشعارات وأصلح حذف اختصارات سطح المكتب المحوّل إلى OneDrive، وقدّم الإصدار v1.2.0 هيكل تطبيق Tauri الأصلي ومثبّت Setup لجميع المستخدمين والتحويل التلقائي من نسخة WPF والتحقق من التحديثات عبر SHA-256 والبناء المحصّن المقيّد.

راجع [إصدارات GitHub](https://github.com/Ayh-m1/Polar-Uninstaller/releases) للملاحظات الكاملة والإصدارات الأقدم.

### التحميل والتشغيل

نزّل أحدث إصدار من [صفحة الإصدارات](https://github.com/Ayh-m1/Polar-Uninstaller/releases):

| الملف | طريقة التشغيل |
| --- | --- |
| `PolarUninstaller.exe` | شغّل الملف التنفيذي المحمول والمستقل مباشرة. |
| `PolarUninstaller-Setup-v1.2.2.exe` | شغّل Setup للتثبيت لجميع المستخدمين في Program Files وإضافة اختصارات قائمة ابدأ وسطح المكتب. |

يطلب البرنامج صلاحيات المسؤول، لذلك ستعرض Windows نافذة التحكم بحساب المستخدم (UAC). ويثبّت Setup بيئة تشغيل Microsoft Edge WebView2 إذا كانت مفقودة، بينما يستخدم الملف المستقل بيئة WebView2 المتوفرة عادةً في Windows 10 و11. الإصدارات غير موقّعة رقميًا بعد، فقد يعرض Windows SmartScreen تحذيرًا عند أول تشغيل؛ تحقق من الملف أولًا.

للتحقق من التنزيل، نفّذ في PowerShell الأمر `Get-FileHash -Algorithm SHA256 -LiteralPath '.\PolarUninstaller.exe'` مع اسم الملف الذي نزّلته، ثم قارن البصمة بالسطر المطابق في ملف `SHA256SUMS.txt` من الإصدار نفسه.

### الأمان والقيود

- انسخ بياناتك المهمة احتياطيًا وراجع الملفات والمجلدات والاختصارات ومفاتيح Registry قبل الحذف. استخدم سلة المحذوفات متى أمكن بدل الحذف النهائي.
- تطابق اسم البرنامج أو الناشر لا يكفي لإثبات الملكية، وتطابق المحتوى لا يعني أن النسخة الاحتياطية غير لازمة. تجنّب إزالة مكتبات الألعاب المشتركة ومكونات Windows وبرامج التشغيل وبرامج الحماية.
- إغلاق مزيل التثبيت أو انتهاء فحص غير مكتمل لا يثبت نجاح الإزالة. راجع النتيجة في سجل النشاط.
- يستعيد «آخر عمليات الإزالة» شعار البرنامج المحذوف من أفضل مصدر متاح. وإذا أُزيل البرنامج قبل الإصدار v1.2.1 ولم تبق أي رسومات مخزنة أو اختصار أو ملف تثبيت، فلن يظهر إلا الحرف الأول من اسمه.

### الشكر والتقدير

**المطوّر:** [Polar](https://github.com/Ayh-m1).

**شكر خاص لـ [MobV2](https://github.com/MobV2)، المختبر الرئيسي للبرنامج،** على تجربته الواسعة وملاحظاته المفصلة التي ساعدت في تحسين Polar Uninstaller.

**الترخيص:** [MIT](LICENSE).

### روابط

[الإبلاغ عن مشكلة](https://github.com/Ayh-m1/Polar-Uninstaller/issues) · [الدعم](https://polarwolves.com/supportus/p1682342912) · [Discord](https://discord.gg/plr)

### سياسة التوقيع الرقمي

يتقدّم المشروع للحصول على خدمة التوقيع المجانية من SignPath. إذا قُبل الطلب، ستُوقّع الإصدارات الرسمية عبر SignPath.io بشهادة صادرة إلى SignPath Foundation. يتولى Ayh-m1 تطوير المشروع ومراجعته والموافقة على طلبات توقيعه.

### سياسة الخصوصية

تتم الإزالة والتنظيف وتصفح الملفات وتحليل التخزين على جهازك. وتُحفظ الإعدادات وعدادات النشاط وبيانات التشخيص وسجل الإزالة وذاكرة الأشعار محليًا. يتصل البرنامج بـ GitHub للتحقق من التحديثات وتنزيلها، وقد يتلقى الموقع بيانات الاتصال المعتادة. عند الضغط على **إرسال** في نافذة الملاحظات والبلاغات، تُرسل فئة البلاغ ونصه وإصدار البرنامج إلى خدمة الملاحظات. [سياسة الخصوصية](PRIVACY.md)

### البناء والتوقيع

تحتاج إلى Windows x64 وNode.js 20 أو أحدث وسلسلة أدوات Rust المستقرة (MSVC) وNSIS. شغّل الأوامر من جذر المستودع:

```powershell
npm ci
npm run tauri build -- --bundles nsis
```

ينتج الملف المستقل في `src-tauri/target/release/PolarUninstaller.exe`، ويُبنى برنامج التثبيت في `src-tauri/target/release/bundle/nsis/Polar Uninstaller_<version>_x64-setup.exe`. ويُحفظ رقم الإصدار متزامنًا في `package.json` و`src-tauri/Cargo.toml` و`src-tauri/tauri.conf.json`.

يبني GitHub Actions الملف التنفيذي والمثبّت ويتحقق منهما، ثم يرفعهما مع `SHA256SUMS.txt`. وإذا قُبل طلب SignPath، فستتطلب طلبات التوقيع موافقة يدوية. ويُحفظ إصدار WPF القديم (v1.1.3 وما قبله) في المجلد `Polar-Uninstaller-WPF/` للرجوع إليه، وليس هو الإصدار الحالي.
