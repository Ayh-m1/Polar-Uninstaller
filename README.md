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

Polar Uninstaller is a fast native Windows utility for 64-bit Windows 10 and 11, built with **Tauri 2**, **Rust**, and **React / TypeScript**. It removes apps and games together with their leftovers, cleans temporary files, analyzes storage, manages files, and shows and ends running apps. The interface supports English and Arabic with a full right-to-left layout, 16 themes, and optional visual effects.

**v1.2.11** is the current release. The 1.2 series is the modern replacement for the older C# / WPF edition: it keeps the same pages and tools, starts faster, and downloads in a fraction of the size. Updating from an older WPF version automatically completes the switch to the new Setup installer and removes leftover files and shortcuts from older versions.

### Using Polar Uninstaller

- **Deep Uninstaller.** Search, sort, or filter Windows programs, Microsoft Store apps, and games, then remove one or many at once. Polar runs the official uninstaller, checks that the program is really gone, and removes its shortcuts with it. It then finds what was left behind: files and folders, Registry entries, services, scheduled tasks, firewall rules, right-click entries, file associations, and usage traces.
- **Leftovers that explain themselves.** Every leftover comes with one short line saying what it was for, and folders tell you what they hold: settings, sign-ins, saves, or just cache. Anything that may belong to another program is marked **Check first** and left unticked. You decide: move it to **Polar Quarantine**, where it can be restored, or delete it for good.
- **One-click game removal.** Works with Steam, Epic Games, Xbox, Ubisoft, Rockstar, Riot, EA, Battle.net, and GOG. Polar closes the launcher and removes that game and its shortcuts only. Recognized save files stay, and if a folder is shared with another game, the official uninstaller runs instead.
- **Quick Cleaner.** User Temp and System Temp are selected by default. Prefetch, Recycle Bin, broken shortcuts, and standby RAM are optional. Each option shows the files, folders, and space it can actually free. Category choices are saved, and emptying the Recycle Bin asks for confirmation.
- **Process Management.** See every running app with the memory it uses, the hungriest on top, next to a live count of every process on your PC. **End** asks the app to close first, and **Force end** is offered only if it refuses. The core of Windows, services, and protection software never appear; a few optional Windows components have their own list, and Windows may start them again.
- **Beside the clock.** Closing the window keeps Polar beside the clock. Click its icon for a small Process Management window that you can move anywhere and that remembers its place. Right-click the icon to open Polar, stop it from staying there, or exit.
- **Dashboard.** See drive usage, installed program count, space freed, and recent removals. Recent Uninstalls shows a real detected size and the real logo for each removed program or game, recovering missing sizes and logos for older entries when possible. Scan a folder to list its largest files and folders; **Refresh** updates the view, and the last completed scan is restored after a restart. **Clear Cache** resets saved scans, dashboard statistics, and uninstall history after confirmation without deleting scanned files.
- **File Browser and Duplicate Finder.** Navigate with breadcrumbs and history, search and sort the current folder, and calculate folder sizes, including AppData, Local, LocalLow, and Roaming. Protected items cannot be deleted or recycled. For one selected item, **Open Folder** opens it in File Explorer and **Open File** selects the file there; the right-click menu can open items or their location, copy paths, move items to the Recycle Bin, or delete them permanently. Open **Find Duplicate Files** from the **…** menu to compare file contents in the chosen folder and its subfolders; **Smart select** marks extra copies and protects one copy per group so you can review before cleaning up.
- **Appearance and updates.** Preview and choose from 16 themes in the Appearance gallery. Your theme is always remembered, the opening screen takes its colors from it, and the window remembers its size, position, and maximized state. **Effects** on Home turns the opening screen, embers, pointer light, and honeycomb background on or off and stays in sync with the title bar star. The update button checks for compatible releases and opens **Update Center**; the update alert follows the active theme and shows release notes in the selected language. Downloads and updates are verified with SHA-256. **What's New** presents each version with filter tabs that count features, improvements, and fixes.

Use **?** or **F1** outside a text field for shortcut help in File Browser and Duplicate Finder. **Ctrl+F** focuses search. With the results list focused, **Ctrl+A** selects all and **Ctrl+D** or **Esc** clears the selection. **Delete** moves selected items to the Recycle Bin, and **Shift+Delete** requests permanent deletion.

### What's new in v1.2.11

- **Process Management.** See what is running and how much memory it takes, then end it in one click.
- **Always within reach.** Polar waits beside the clock and opens a small window you can put anywhere on your screen.
- **Watch the difference.** Memory and the live process count update as soon as you end an app or a game.
- **Safe by design.** The core of Windows, services, and protection software never appear, so you cannot end them by mistake.
- **Also recent:** v1.2.10 made Deep Uninstall automatic, even for stubborn programs, and v1.2.9 removed ghost shortcuts and made every leftover explain itself.

See [GitHub Releases](https://github.com/Ayh-m1/Polar-Uninstaller/releases) for full notes and older versions.

### Download and run

Download the latest release from the [Releases page](https://github.com/Ayh-m1/Polar-Uninstaller/releases):

| File | How to run |
| --- | --- |
| `PolarUninstaller.exe` | Run the standalone portable executable directly. |
| `PolarUninstaller-Setup-v1.2.11.exe` | Run Setup to install for all users in Program Files and add Start menu and desktop shortcuts. |

The app asks for administrator permission, so Windows shows a User Account Control prompt. Setup installs the Microsoft Edge WebView2 runtime if it is missing; the standalone executable uses the WebView2 runtime already available on Windows 10 and 11. Releases are not code-signed yet, so Windows SmartScreen may warn you the first time you run a file. Verify your download first.

To verify a download, run `Get-FileHash -Algorithm SHA256 -LiteralPath '.\PolarUninstaller.exe'` in PowerShell (use the name of the file you downloaded) and compare the result with the matching entry in `SHA256SUMS.txt` from the same release.

### Safety and limitations

- Back up important data and review selected files, folders, shortcuts, and Registry entries before deletion. Prefer the Recycle Bin to permanent deletion.
- A matching name or publisher does not prove ownership, and identical contents do not make a backup disposable. Avoid removing shared game libraries, Windows components, drivers, and security software.
- A closed uninstaller or incomplete scan does not establish that removal succeeded. Review the outcome in the Activity Log.
- Recent Uninstalls recovers a removed program's logo from the best available source. If the app was removed before v1.2.1 and no cached artwork, shortcut, or installer remains, only the initial letter can be shown.

### Credits

**Developer:** [Polar](https://github.com/Ayh-m1).

### Links

[Report an issue](https://github.com/Ayh-m1/Polar-Uninstaller/issues) · [Support](https://polarwolves.com/supportus/p1682342912) · [Discord](https://discord.gg/plr)

### Privacy Policy

Removal, cleanup, file browsing, storage analysis, and process management run locally. Settings, activity counters, diagnostics, uninstall history, and the icon cache are stored on the device. Update checks and downloads contact GitHub, which may receive standard connection information. **Feedback & Reports** sends the selected category, message, and app version to the feedback service when you choose **Send**. [Privacy policy](PRIVACY.md)

---

## العربية

### نظرة عامة

Polar Uninstaller أداة سريعة أصلية لنظام Windows بمعمارية 64 بت، تعمل على Windows 10 و11، ومبنية باستخدام **Tauri 2** و**Rust** و**React / TypeScript**. تزيل البرامج والألعاب مع بقاياها، وتنظّف الملفات المؤقتة، وتحلّل مساحة التخزين، وتدير الملفات، وتعرض التطبيقات العاملة وتنهيها. تدعم الواجهة اللغتين الإنجليزية والعربية مع تخطيط كامل من اليمين إلى اليسار، و16 مظهرًا، ومؤثرات بصرية اختيارية.

الإصدار **v1.2.11** هو الإصدار الحالي، وسلسلة 1.2 هي البديل الحديث لإصدار C# / WPF القديم: تحافظ على الصفحات والأدوات نفسها، وتبدأ أسرع، وحجم تنزيلها أصغر بكثير. وعند التحديث من إصدار WPF قديم يكتمل التحويل تلقائيًا إلى مثبّت Setup الجديد وتُحذف الملفات والاختصارات المتبقية من الإصدارات الأقدم.

### استخدام البرنامج

- **الإزالة العميقة.** ابحث في برامج Windows وتطبيقات Microsoft Store والألعاب ورتّبها وصفِّها، ثم احذف واحدًا أو عدة عناصر معًا. يشغّل Polar أداة الإزالة الرسمية، ويتأكد أن البرنامج زال فعلًا، ويحذف اختصاراته معه. ثم يبحث عمّا تركه خلفه: الملفات والمجلدات وعناصر الريجستري والخدمات والمهام المجدولة وقواعد جدار الحماية وخيارات الزر الأيمن وربط الملفات وآثار الاستخدام.
- **مخلفات تشرح نفسها.** تحت كل مخلفة سطر قصير يخبرك ما فائدتها، والمجلدات تخبرك بما فيها: إعدادات أو تسجيلات دخول أو تقدّم محفوظ أو مجرد كاش. وما قد يخص برنامجًا آخر تجد عليه علامة **تأكد أولًا** ويبقى غير محدد. القرار لك: تنقلها إلى **حجر Polar** وتسترجعها متى أردت، أو تحذفها نهائيًا.
- **حذف الألعاب بضغطة واحدة.** يعمل مع Steam وEpic Games وXbox وUbisoft وRockstar وRiot وEA وBattle.net وGOG. يُغلق Polar المشغّل ويحذف اللعبة واختصاراتها فقط. تبقى ملفات الحفظ المعروفة، وإذا كان المجلد مشتركًا مع لعبة أخرى تعمل أداة الإزالة الرسمية.
- **التنظيف السريع.** ملفات المستخدم المؤقتة وملفات النظام المؤقتة محددة افتراضيًا، ويمكن اختيار Prefetch وسلة المحذوفات والاختصارات المعطلة وذاكرة الاستعداد. يعرض كل خيار الملفات والمجلدات والمساحة التي ستتحرر فعلًا. تُحفظ اختيارات الفئات، ويطلب تفريغ سلة المحذوفات تأكيدًا.
- **إدارة العمليات.** شاهد كل تطبيق يعمل وكم يأخذ من الذاكرة، والأكثر استهلاكًا في الأعلى، مع عدد حي لكل عمليات جهازك. يطلب زر **إنهاء** من التطبيق الإغلاق أولًا، ولا يظهر **إنهاء إجباري** إلا إذا رفض. لا تظهر عمليات ويندوز الأساسية ولا خدماته ولا برامج الحماية؛ ولبعض مكونات ويندوز الاختيارية قائمة خاصة، وقد يعيد ويندوز تشغيلها.
- **بجانب الساعة.** عند إغلاق النافذة يبقى Polar بجانب الساعة. اضغط أيقونته لتفتح نافذة صغيرة لإدارة العمليات، تحركها أينما شئت وتتذكر مكانها. واضغطها بالزر الأيمن لفتح Polar، أو إيقاف بقائه بجانب الساعة، أو إنهائه.
- **لوحة المعلومات.** تعرض استخدام الأقراص وعدد البرامج المثبتة والمساحة المحرّرة وآخر عمليات الإزالة. وتعرض «آخر عمليات الإزالة» الحجم الحقيقي المكتشف والشعار الحقيقي لكل برنامج أو لعبة مُزالة، مع استعادة الأحجام والشعارات المفقودة للسجلات القديمة متى أمكن. افحص مجلدًا لعرض أكبر ملفاته ومجلداته؛ ويحدّث زر **تحديث** البيانات، وتُستعاد آخر عملية فحص مكتملة بعد إعادة التشغيل. ويعيد **إزالة الكاش** ضبط الفحوص المحفوظة وإحصاءات اللوحة وسجل الإزالة بعد التأكيد من دون حذف الملفات المفحوصة.
- **متصفح الملفات والبحث عن المكررات.** تنقّل عبر مسار المجلد وسجل الرجوع، وابحث داخل المجلد الحالي ورتّب محتوياته واحسب أحجام المجلدات، بما في ذلك AppData وLocal وLocalLow وRoaming. لا يمكن حذف العناصر المحمية أو نقلها إلى سلة المحذوفات. وعند تحديد عنصر واحد يفتح **افتح المجلد** موقعه في مستكشف الملفات، ويعرض **افتح الملف** الملف محددًا هناك؛ وتتيح قائمة الزر الأيمن فتح العناصر أو مواقعها ونسخ المسارات والنقل إلى سلة المحذوفات أو الحذف النهائي. افتح **البحث عن الملفات المكررة** من قائمة **…** لمقارنة محتوى الملفات في المجلد المحدد ومجلداته الفرعية؛ ويحدد **التحديد الذكي** النسخ الزائدة ويحمي نسخة واحدة في كل مجموعة لتراجع التحديد قبل التنظيف.
- **المظهر والتحديثات.** عاين واختر من بين 16 مظهرًا في معرض المظاهر. يُحفظ المظهر دائمًا، وتأخذ شاشة الافتتاح ألوانها منه، وتحتفظ النافذة بحجمها وموضعها وحالة تكبيرها. ويشغّل زر **المؤثرات** في الرئيسية شاشة الافتتاح والجمرات وضوء المؤشر وخلفية قرص العسل أو يوقفها، ويبقى متزامنًا مع نجمة شريط العنوان. يتحقق زر التحديث من الإصدارات المتوافقة ويفتح **مركز التحديث**، ويتبع تنبيه التحديث لون المظهر النشط ويعرض ملاحظات الإصدار باللغة المختارة. ويتم التحقق من التنزيلات والتحديثات عبر SHA-256. وتعرض صفحة **ما الجديد** كل إصدار بتبويبات تصفية تعدّ الميزات والتحسينات والإصلاحات.

تجد مساعدة الاختصارات في متصفح الملفات والبحث عن المكررات عبر زر **?** أو مفتاح F1 خارج حقول النص. استخدم Ctrl+F للانتقال إلى البحث. وعندما تكون قائمة النتائج نشطة، يحدد Ctrl+A الكل، ويلغي Ctrl+D أو Esc التحديد. وينقل Delete العناصر المحددة إلى سلة المحذوفات، ويطلب Shift+Delete حذفها نهائيًا.

### ما الجديد في v1.2.11

- **إدارة العمليات.** شاهد ما يعمل وكم يأخذ من الذاكرة، ثم أنهه بضغطة.
- **قريب منك دائمًا.** ينتظرك Polar بجانب الساعة، ويفتح لك نافذة صغيرة تضعها أينما شئت على شاشتك.
- **شاهد الفرق بنفسك.** تتحدث الذاكرة وعدد العمليات فور إنهاء تطبيق أو لعبة.
- **آمنة من الأساس.** عمليات ويندوز الأساسية وخدماته وبرامج الحماية لا تظهر أبدًا، فلا تنهيها بالخطأ.
- **ومن الجديد القريب:** جعل الإصدار v1.2.10 الإزالة العميقة تلقائية حتى مع البرامج العنيدة، وأنهى الإصدار v1.2.9 الاختصارات الوهمية وجعل كل مخلفة تشرح نفسها.

راجع [إصدارات GitHub](https://github.com/Ayh-m1/Polar-Uninstaller/releases) للملاحظات الكاملة والإصدارات الأقدم.

### التحميل والتشغيل

نزّل أحدث إصدار من [صفحة الإصدارات](https://github.com/Ayh-m1/Polar-Uninstaller/releases):

| الملف | طريقة التشغيل |
| --- | --- |
| `PolarUninstaller.exe` | شغّل الملف التنفيذي المحمول والمستقل مباشرة. |
| `PolarUninstaller-Setup-v1.2.11.exe` | شغّل Setup للتثبيت لجميع المستخدمين في Program Files وإضافة اختصارات قائمة ابدأ وسطح المكتب. |

يطلب البرنامج صلاحيات المسؤول، لذلك ستعرض Windows نافذة التحكم بحساب المستخدم (UAC). ويثبّت Setup بيئة تشغيل Microsoft Edge WebView2 إذا كانت مفقودة، بينما يستخدم الملف المستقل بيئة WebView2 المتوفرة عادةً في Windows 10 و11. الإصدارات غير موقّعة رقميًا بعد، فقد يعرض Windows SmartScreen تحذيرًا عند أول تشغيل؛ تحقق من الملف أولًا.

للتحقق من التنزيل، نفّذ في PowerShell الأمر `Get-FileHash -Algorithm SHA256 -LiteralPath '.\PolarUninstaller.exe'` مع اسم الملف الذي نزّلته، ثم قارن البصمة بالسطر المطابق في ملف `SHA256SUMS.txt` من الإصدار نفسه.

### الأمان والقيود

- انسخ بياناتك المهمة احتياطيًا وراجع الملفات والمجلدات والاختصارات ومفاتيح Registry قبل الحذف. استخدم سلة المحذوفات متى أمكن بدل الحذف النهائي.
- تطابق اسم البرنامج أو الناشر لا يكفي لإثبات الملكية، وتطابق المحتوى لا يعني أن النسخة الاحتياطية غير لازمة. تجنّب إزالة مكتبات الألعاب المشتركة ومكونات Windows وبرامج التشغيل وبرامج الحماية.
- إغلاق مزيل التثبيت أو انتهاء فحص غير مكتمل لا يثبت نجاح الإزالة. راجع النتيجة في سجل النشاط.
- يستعيد «آخر عمليات الإزالة» شعار البرنامج المحذوف من أفضل مصدر متاح. وإذا أُزيل البرنامج قبل الإصدار v1.2.1 ولم تبق أي رسومات مخزنة أو اختصار أو ملف تثبيت، فلن يظهر إلا الحرف الأول من اسمه.

### الشكر والتقدير

**المطوّر:** [Polar](https://github.com/Ayh-m1).

### روابط

[الإبلاغ عن مشكلة](https://github.com/Ayh-m1/Polar-Uninstaller/issues) · [الدعم](https://polarwolves.com/supportus/p1682342912) · [Discord](https://discord.gg/plr)

### سياسة الخصوصية

تتم الإزالة والتنظيف وتصفح الملفات وتحليل التخزين وإدارة العمليات على جهازك. وتُحفظ الإعدادات وعدادات النشاط وبيانات التشخيص وسجل الإزالة وذاكرة الأشعار محليًا. يتصل البرنامج بـ GitHub للتحقق من التحديثات وتنزيلها، وقد يتلقى الموقع بيانات الاتصال المعتادة. عند الضغط على **إرسال** في نافذة الملاحظات والبلاغات، تُرسل فئة البلاغ ونصه وإصدار البرنامج إلى خدمة الملاحظات. [سياسة الخصوصية](PRIVACY.md)
