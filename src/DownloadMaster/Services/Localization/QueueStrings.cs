namespace DownloadMaster.Services.Localization;

/// <summary>Strings for queues, scheduler, categories, batch downloads, clipboard monitor and autostart. Keys here override the legacy tables (see LocalizationService.Get).</summary>
public static class QueueStrings
{
    public static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>
    {
        // Settings
        ["SettingsSortCategories"] = "Sort downloads into category folders (Video, Music, Programs, Compressed, Documents, Images, Other)",
        ["SettingsClipboardMonitor"] = "Watch the clipboard for download links",
        ["SettingsStartWithOs"] = "Start DownloadMaster when I sign in (in the tray)",
        ["SettingsStartWithOsFailed"] = "Could not change the sign-in setting: {0}",
        ["SettingsSchedulerHeader"] = "Queue scheduler",
        ["SettingsSchedulerStart"] = "Start downloads at",
        ["SettingsSchedulerStop"] = "Pause downloads at",
        ["SettingsSchedulerHint"] = "Daily, local time (24-hour HH:mm). Outside the window new downloads wait; at the stop time running file downloads pause and resume in the next window.",
        ["SettingsSchedulerInvalidTime"] = "Enter the time as HH:mm (for example 02:00).",
        ["SettingsBrowserExtension"] = "Browser extension…",
        ["SettingsAfterDownloadHeader"] = "When a file download finishes",
        ["SettingsExtractArchives"] = "Extract archives (zip, 7z, rar, tar) into a folder next to the file",
        ["SettingsDeleteArchive"] = "Delete the archive after a successful extraction",
        ["SettingsScanAntivirus"] = "Scan the file with the antivirus (Windows Defender; ClamAV on macOS / Linux)",
        ["SettingsAfterDownloadHint"] = "7z, rar, split and .tar.xz archives need 7-Zip. Multi-part sets are extracted once every part is downloaded. A detected threat is shown in the download list; the file is never deleted.",

        // One-time notice when the window first hides to the tray
        ["TrayNoticeTitle"] = "DownloadMaster is still running",
        ["TrayNoticeBody"] = "Downloads keep going in the background. Click the tray icon to open the window again, or choose Exit there to quit.",
        ["TrayNoticeBodyMac"] = "Downloads keep going in the background. Click the menu bar icon to open the window again, or choose Exit there to quit.",

        // Queue header
        ["QueueWhenDone"] = "When all downloads finish:",
        ["FinishNothing"] = "Do nothing",
        ["FinishSleep"] = "Sleep",
        ["FinishShutDown"] = "Shut down",
        ["FinishQuitApp"] = "Quit DownloadMaster",
        ["QueueScheduledFor"] = "Scheduled for {0}",
        ["QueueScheduleWindow"] = "Scheduler: {0}",
        ["QueueScheduleHeld"] = "{0} waiting for {1}",
        ["QueueStartNow"] = "Start now",

        // Named queues and per-download options
        ["QueueMain"] = "Main",
        ["QueueMoveTo"] = "Move to queue",
        ["QueueItemOptions"] = "Speed limit and queue",
        ["QueueInterrupted"] = "Stopped when DownloadMaster closed. Click Retry to continue.",
        ["QueueNeedsBrowser"] = "This download needs your browser login, which is not kept on disk. Download it again in the browser to continue it.",
        ["SettingsQueues"] = "Download queues…",
        ["SettingsIdleLimit"] = "Lift the speed limit when I am away from the computer for",
        ["SettingsIdleMinutes"] = "minutes",
        ["QueuesTitle"] = "Download queues",
        ["QueuesHint"] = "Each queue runs beside the Main queue with its own number of downloads, speed limit and daily window. The global speed limit still applies to all of them together.",
        ["QueuesEmpty"] = "Only the Main queue so far.",
        ["QueuesAdd"] = "Add a queue",
        ["QueuesNewName"] = "Media",
        ["QueuesMedia"] = "Queue for new videos:",
        ["QueuesName"] = "Name",
        ["QueuesAtOnce"] = "Downloads at once",
        ["QueuesSpeed"] = "Speed limit in KB/s (0 = none)",
        ["QueuesBadName"] = "Every queue needs its own name, other than Main.",

        // Finish countdown
        ["FinishCountdownTitle"] = "All downloads finished",
        ["FinishCountdownSleep"] = "The computer will sleep in {0} seconds.",
        ["FinishCountdownShutDown"] = "The computer will shut down in {0} seconds.",
        ["FinishCountdownQuitApp"] = "DownloadMaster will quit in {0} seconds.",
        ["FinishCountdownNow"] = "Do it now",
        ["FinishCountdownCancel"] = "Cancel",
        ["FinishActionFailed"] = "Could not run the finish action: {0}",

        // Batch downloader
        ["BatchButton"] = "Batch download…",
        ["BatchTitle"] = "Batch download",
        ["BatchHint"] = "Use [from-to] ranges: part_[01-20].rar (zero padding is kept), img_[a-f].jpg (letters), shot_[0-100:5].png (step 5). Several ranges multiply.",
        ["BatchPatternPlaceholder"] = "https://example.com/part_[01-20].rar",
        ["BatchPreview"] = "Preview",
        ["BatchCount"] = "{0} links",
        ["BatchMore"] = "… and {0} more",
        ["BatchNoPattern"] = "Add a range like [1-10] or [a-f] to the link.",
        ["BatchInvalid"] = "Invalid pattern: {0}",
        ["BatchInvalidUrl"] = "The expanded links must start with http:// or https://.",
        ["BatchQueueAll"] = "Download all",
        ["BatchQueued"] = "{0} downloads added to the queue.",

        // Copy SHA-256
        ["CopySha256"] = "Copy SHA-256",
        ["CopySha256Copied"] = "SHA-256 copied to the clipboard.",
    };

    public static readonly IReadOnlyDictionary<string, string> Arabic = new Dictionary<string, string>
    {
        ["SettingsSortCategories"] = "فرز التنزيلات في مجلدات حسب النوع (فيديو، موسيقى، برامج، مضغوطة، مستندات، صور، أخرى)",
        ["SettingsClipboardMonitor"] = "مراقبة الحافظة لالتقاط روابط التنزيل",
        ["SettingsStartWithOs"] = "تشغيل DownloadMaster عند تسجيل الدخول (في شريط النظام)",
        ["SettingsStartWithOsFailed"] = "تعذر تغيير إعداد التشغيل عند تسجيل الدخول: {0}",
        ["SettingsSchedulerHeader"] = "جدولة قائمة التنزيل",
        ["SettingsSchedulerStart"] = "بدء التنزيلات عند",
        ["SettingsSchedulerStop"] = "إيقاف التنزيلات مؤقتاً عند",
        ["SettingsSchedulerHint"] = "يومياً بالتوقيت المحلي (24 ساعة HH:mm). خارج الفترة تنتظر التنزيلات الجديدة؛ وعند وقت الإيقاف تتوقف تنزيلات الملفات الجارية مؤقتاً وتُستأنف في الفترة التالية.",
        ["SettingsSchedulerInvalidTime"] = "أدخل الوقت بصيغة HH:mm (مثلاً 02:00).",
        ["SettingsBrowserExtension"] = "إضافة المتصفح…",
        ["SettingsAfterDownloadHeader"] = "عند انتهاء تنزيل ملف",
        ["SettingsExtractArchives"] = "فك ضغط الأرشيفات (zip، 7z، rar، tar) في مجلد بجانب الملف",
        ["SettingsDeleteArchive"] = "حذف الأرشيف بعد نجاح فك الضغط",
        ["SettingsScanAntivirus"] = "فحص الملف بمكافح الفيروسات (Windows Defender؛ ClamAV على macOS / Linux)",
        ["SettingsAfterDownloadHint"] = "أرشيفات 7z وrar والمقسّمة و.tar.xz تحتاج إلى 7-Zip. يتم فك ضغط المجموعات متعددة الأجزاء بعد تنزيل كل الأجزاء. يظهر أي تهديد مكتشف في قائمة التنزيل، ولا يُحذف الملف أبداً.",

        ["TrayNoticeTitle"] = "DownloadMaster لا يزال يعمل",
        ["TrayNoticeBody"] = "تستمر التنزيلات في الخلفية. انقر أيقونة شريط النظام لفتح النافذة مرة أخرى، أو اختر خروج من هناك للإغلاق.",
        ["TrayNoticeBodyMac"] = "تستمر التنزيلات في الخلفية. انقر أيقونة شريط القوائم لفتح النافذة مرة أخرى، أو اختر خروج من هناك للإغلاق.",

        ["QueueWhenDone"] = "عند انتهاء كل التنزيلات:",
        ["FinishNothing"] = "لا شيء",
        ["FinishSleep"] = "سكون",
        ["FinishShutDown"] = "إيقاف التشغيل",
        ["FinishQuitApp"] = "إغلاق DownloadMaster",
        ["QueueScheduledFor"] = "مجدول عند {0}",
        ["QueueScheduleWindow"] = "الجدولة: {0}",
        ["QueueScheduleHeld"] = "{0} بانتظار {1}",
        ["QueueStartNow"] = "ابدأ الآن",

        ["QueueMain"] = "الرئيسية",
        ["QueueMoveTo"] = "نقل إلى قائمة",
        ["QueueItemOptions"] = "حد السرعة والقائمة",
        ["QueueInterrupted"] = "توقف عند إغلاق DownloadMaster. اضغط إعادة المحاولة للمتابعة.",
        ["QueueNeedsBrowser"] = "يحتاج هذا التنزيل إلى تسجيل دخولك في المتصفح، وهو لا يُحفظ على القرص. نزّله مرة أخرى من المتصفح لمتابعته.",
        ["SettingsQueues"] = "قوائم التنزيل…",
        ["SettingsIdleLimit"] = "رفع حد السرعة عند ابتعادي عن الكمبيوتر لمدة",
        ["SettingsIdleMinutes"] = "دقائق",
        ["QueuesTitle"] = "قوائم التنزيل",
        ["QueuesHint"] = "تعمل كل قائمة إلى جانب القائمة الرئيسية بعدد تنزيلات وحد سرعة وفترة يومية خاصة بها. ويبقى حد السرعة العام مطبقاً عليها كلها معاً.",
        ["QueuesEmpty"] = "لا توجد سوى القائمة الرئيسية حتى الآن.",
        ["QueuesAdd"] = "إضافة قائمة",
        ["QueuesNewName"] = "الوسائط",
        ["QueuesMedia"] = "قائمة الفيديوهات الجديدة:",
        ["QueuesName"] = "الاسم",
        ["QueuesAtOnce"] = "تنزيلات في الوقت نفسه",
        ["QueuesSpeed"] = "حد السرعة بالكيلوبايت/ث (0 = بلا حد)",
        ["QueuesBadName"] = "تحتاج كل قائمة إلى اسم خاص بها غير اسم القائمة الرئيسية.",

        ["FinishCountdownTitle"] = "انتهت كل التنزيلات",
        ["FinishCountdownSleep"] = "سيدخل الكمبيوتر في وضع السكون خلال {0} ثانية.",
        ["FinishCountdownShutDown"] = "سيتم إيقاف تشغيل الكمبيوتر خلال {0} ثانية.",
        ["FinishCountdownQuitApp"] = "سيتم إغلاق DownloadMaster خلال {0} ثانية.",
        ["FinishCountdownNow"] = "نفّذ الآن",
        ["FinishCountdownCancel"] = "إلغاء",
        ["FinishActionFailed"] = "تعذر تنفيذ الإجراء: {0}",

        ["BatchButton"] = "تنزيل دفعة…",
        ["BatchTitle"] = "تنزيل دفعة",
        ["BatchHint"] = "استخدم نطاقات [من-إلى]: part_[01-20].rar (مع الحفاظ على الأصفار)، img_[a-f].jpg (أحرف)، shot_[0-100:5].png (بخطوة 5). النطاقات المتعددة تتضاعف.",
        ["BatchPatternPlaceholder"] = "https://example.com/part_[01-20].rar",
        ["BatchPreview"] = "معاينة",
        ["BatchCount"] = "{0} رابط",
        ["BatchMore"] = "… و{0} أخرى",
        ["BatchNoPattern"] = "أضف نطاقاً مثل [1-10] أو [a-f] إلى الرابط.",
        ["BatchInvalid"] = "نمط غير صالح: {0}",
        ["BatchInvalidUrl"] = "يجب أن تبدأ الروابط بـ http:// أو https://.",
        ["BatchQueueAll"] = "تنزيل الكل",
        ["BatchQueued"] = "تمت إضافة {0} تنزيل إلى القائمة.",

        ["CopySha256"] = "نسخ SHA-256",
        ["CopySha256Copied"] = "تم نسخ SHA-256 إلى الحافظة.",
    };
}
