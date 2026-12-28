namespace CyrFlip
{
    /// <summary>
    /// Personal access mode, "My devices", link screen, and quiet notice strings
    /// (<c>REMOTE-CONTROL</c> 0.29, <c>WINDOW.md</c> 0.29 section 6, <c>PERSONAL-ACCESS-WORDS.md</c>, CYRFLP-0603).
    /// EN/RU/UK are verbatim from the contract; the other 10 columns are the shared portfolio translations with
    /// positional <c>{0}</c> placeholders for <see cref="Localization.Format"/>. Storage-only <c>offered-*</c> and
    /// <c>my-devices-open-files</c> keys are omitted; <c>"Remove"</c> and <c>"Recent requests"</c> are already
    /// registered in <c>Localization.RemoteCommands.cs</c>.
    /// </summary>
    internal static partial class Localization
    {
        private static void AddPersonalAccessStrings()
        {
            // my-devices
            Add("My devices",
                ru: "Мои устройства", uk: "Мої пристрої",
                de: "Meine Geräte", it: "I miei dispositivi",
                es: "Mis dispositivos", fr: "Mes appareils",
                pt: "Meus dispositivos", ar: "أجهزتي",
                hi: "मेरे डिवाइस", bn: "আমার ডিভাইসগুলো",
                ur: "میرے آلات", zh: "我的设备");
            // my-devices-add
            Add("Add device",
                ru: "Добавить устройство", uk: "Додати пристрій",
                de: "Gerät hinzufügen", it: "Aggiungi dispositivo",
                es: "Añadir dispositivo", fr: "Ajouter un appareil",
                pt: "Adicionar dispositivo", ar: "إضافة جهاز",
                hi: "डिवाइस जोड़ें", bn: "ডিভাইস যোগ করুন",
                ur: "آلہ شامل کریں", zh: "添加设备");
            // my-devices-control
            Add("Control",
                ru: "Управлять", uk: "Керувати",
                de: "Steuern", it: "Controlla",
                es: "Controlar", fr: "Contrôler",
                pt: "Controlar", ar: "تحكم",
                hi: "नियंत्रित करें", bn: "নিয়ন্ত্রণ করুন",
                ur: "کنٹرول کریں", zh: "控制");
            // my-devices-empty
            Add("No linked devices yet. Add a device to open its files and control it.",
                ru: "Связанных устройств пока нет. Добавьте устройство, чтобы открывать его файлы и управлять им.",
                uk: "Пов'язаних пристроїв поки немає. Додайте пристрій, щоб відкривати його файли й керувати ним.",
                de: "Noch keine verknüpften Geräte. Fügen Sie ein Gerät hinzu, um seine Dateien zu öffnen und es zu steuern.",
                it: "Nessun dispositivo collegato. Aggiungi un dispositivo per aprire i suoi file e controllarlo.",
                es: "Aún no hay dispositivos vinculados. Añade un dispositivo para abrir sus archivos y controlarlo.",
                fr: "Aucun appareil associé pour le moment. Ajoutez un appareil pour ouvrir ses fichiers et le contrôler.",
                pt: "Ainda não há dispositivos vinculados. Adicione um dispositivo para abrir os arquivos dele e controlá-lo.",
                ar: "لا توجد أجهزة مرتبطة بعد. أضف جهازا لفتح ملفاته والتحكم فيه.",
                hi: "अभी कोई लिंक किया गया डिवाइस नहीं है। किसी डिवाइस की फ़ाइलें खोलने और उसे नियंत्रित करने के लिए उसे जोड़ें।",
                bn: "এখনও কোনো লিঙ্ক করা ডিভাইস নেই। ফাইল খুলতে এবং নিয়ন্ত্রণ করতে একটি ডিভাইস যোগ করুন।",
                ur: "ابھی کوئی منسلک آلہ نہیں ہے۔ کسی آلے کی فائلیں کھولنے اور اسے کنٹرول کرنے کے لیے اسے شامل کریں۔",
                zh: "还没有已关联的设备。添加设备即可打开其文件并控制它。");
            // my-devices-upgrade-offer
            Add("Make your devices work together without questions",
                ru: "Сделать так, чтобы ваши устройства работали вместе без вопросов",
                uk: "Зробити так, щоб ваші пристрої працювали разом без запитань",
                de: "Ihre Geräte ohne Nachfragen zusammenarbeiten lassen",
                it: "Fai lavorare insieme i tuoi dispositivi senza domande",
                es: "Haz que tus dispositivos trabajen juntos sin preguntas",
                fr: "Faire fonctionner vos appareils ensemble sans questions",
                pt: "Fazer seus dispositivos trabalharem juntos sem perguntas",
                ar: "اجعل أجهزتك تعمل معا دون أسئلة",
                hi: "अपने डिवाइस को बिना सवालों के एक साथ काम करने दें",
                bn: "আপনার ডিভাইসগুলোকে কোনো প্রশ্ন ছাড়াই একসাথে কাজ করতে দিন",
                ur: "اپنے آلات کو بغیر سوالات کے ایک ساتھ کام کرنے دیں",
                zh: "让你的设备无需询问即可协同工作");
            // my-devices-update-device
            Add("Update the program on this device to link it",
                ru: "Обновите программу на этом устройстве, чтобы связать его",
                uk: "Оновіть програму на цьому пристрої, щоб пов'язати його",
                de: "Aktualisieren Sie das Programm auf diesem Gerät, um es zu verknüpfen",
                it: "Aggiorna il programma su questo dispositivo per collegarlo",
                es: "Actualiza el programa en este dispositivo para vincularlo",
                fr: "Mettez à jour le programme sur cet appareil pour l'associer",
                pt: "Atualize o programa neste dispositivo para vinculá-lo",
                ar: "حدّث البرنامج على هذا الجهاز لربطه",
                hi: "इसे लिंक करने के लिए इस डिवाइस पर प्रोग्राम अपडेट करें",
                bn: "এটি লিঙ্ক করতে এই ডিভাইসে প্রোগ্রামটি আপডেট করুন",
                ur: "اسے منسلک کرنے کے لیے اس آلے پر پروگرام اپ ڈیٹ کریں",
                zh: "更新此设备上的程序以关联它");
            // my-devices-server-update
            Add("This server needs an update for personal mode. The program keeps working as before.",
                ru: "Серверу нужно обновление для личного режима. Программа продолжает работать как раньше.",
                uk: "Серверу потрібне оновлення для особистого режиму. Програма продовжує працювати як раніше.",
                de: "Dieser Server benötigt ein Update für den persönlichen Modus. Das Programm arbeitet wie bisher weiter.",
                it: "Questo server richiede un aggiornamento per la modalità personale. Il programma continua a funzionare come prima.",
                es: "Este servidor necesita una actualización para el modo personal. El programa sigue funcionando como antes.",
                fr: "Ce serveur nécessite une mise à jour pour le mode personnel. Le programme continue de fonctionner comme avant.",
                pt: "Este servidor precisa de uma atualização para o modo pessoal. O programa continua funcionando como antes.",
                ar: "يحتاج هذا الخادم إلى تحديث للوضع الشخصي. يستمر البرنامج في العمل كما كان من قبل.",
                hi: "व्यक्तिगत मोड के लिए इस सर्वर को अपडेट की आवश्यकता है। प्रोग्राम पहले की तरह काम करता रहता है।",
                bn: "ব্যক্তিগত মোডের জন্য এই সার্ভারে একটি আপডেট প্রয়োজন। প্রোগ্রামটি আগের মতোই কাজ করতে থাকবে।",
                ur: "ذاتی موڈ کے لیے اس سرور کو اپ ڈیٹ کی ضرورت ہے۔ پروگرام پہلے کی طرح کام کرتا رہے گا۔",
                zh: "此服务器需要更新才能支持个人模式。程序仍像以前一样正常工作。");
            // access-mode
            Add("Access mode",
                ru: "Режим доступа", uk: "Режим доступу",
                de: "Zugriffsmodus", it: "Modalità di accesso",
                es: "Modo de acceso", fr: "Mode d'accès",
                pt: "Modo de acesso", ar: "وضع الوصول",
                hi: "एक्सेस मोड", bn: "অ্যাক্সেস মোড",
                ur: "رسائی کا موڈ", zh: "访问模式");
            // access-mode.personal
            Add("Personal",
                ru: "Личный", uk: "Особистий",
                de: "Persönlich", it: "Personale",
                es: "Personal", fr: "Personnel",
                pt: "Pessoal", ar: "شخصي",
                hi: "व्यक्तिगत", bn: "ব্যক্তিগত",
                ur: "ذاتی", zh: "个人");
            // access-mode.strict
            Add("Strict",
                ru: "Строгий", uk: "Суворий",
                de: "Streng", it: "Rigoroso",
                es: "Estricto", fr: "Strict",
                pt: "Rigoroso", ar: "صارم",
                hi: "सख्त", bn: "কঠোর",
                ur: "سخت", zh: "严格");
            // access-mode-note
            Add("Personal mode lets your linked devices open files and run commands without questions. Strict mode asks and checks each permission.",
                ru: "В личном режиме связанные устройства открывают файлы и выполняют команды без вопросов. В строгом режиме каждое разрешение проверяется и запрашивается отдельно.",
                uk: "В особистому режимі пов'язані пристрої відкривають файли й виконують команди без запитань. У суворому режимі кожен дозвіл перевіряється і запитується окремо.",
                de: "Im persönlichen Modus können Ihre verknüpften Geräte Dateien öffnen und Befehle ohne Nachfragen ausführen. Im strengen Modus wird jede Berechtigung einzeln abgefragt und geprüft.",
                it: "La modalità personale consente ai dispositivi collegati di aprire file ed eseguire comandi senza domande. La modalità rigorosa chiede e controlla ogni autorizzazione.",
                es: "El modo personal permite que tus dispositivos vinculados abran archivos y ejecuten comandos sin preguntas. El modo estricto pregunta y comprueba cada permiso.",
                fr: "Le mode personnel permet à vos appareils associés d'ouvrir des fichiers et d'exécuter des commandes sans questions. Le mode strict demande et vérifie chaque autorisation.",
                pt: "O modo pessoal permite que seus dispositivos vinculados abram arquivos e executem comandos sem perguntas. O modo rigoroso pergunta e verifica cada permissão.",
                ar: "يتيح الوضع الشخصي لأجهزتك المرتبطة فتح الملفات وتنفيذ الأوامر دون أسئلة. أما الوضع الصارم فيسأل ويتحقق من كل إذن على حدة.",
                hi: "व्यक्तिगत मोड आपके लिंक किए गए डिवाइस को बिना सवालों के फ़ाइलें खोलने और कमांड चलाने देता है। सख्त मोड हर अनुमति को अलग से पूछता और जांचता है।",
                bn: "ব্যক্তিগত মোডে আপনার লিঙ্ক করা ডিভাইসগুলো কোনো প্রশ্ন ছাড়াই ফাইল খুলতে এবং কমান্ড চালাতে পারে। কঠোর মোডে প্রতিটি অনুমতি জিজ্ঞাসা করে যাচাই করা হয়।",
                ur: "ذاتی موڈ آپ کے منسلک آلات کو بغیر سوالات کے فائلیں کھولنے اور کمانڈز چلانے دیتا ہے۔ سخت موڈ ہر اجازت پوچھتا اور چیک کرتا ہے۔",
                zh: "个人模式允许已关联的设备无需询问即可打开文件和运行命令。严格模式会逐项询问并检查权限。");
            // link-screen
            Add("Link a device",
                ru: "Связать устройство", uk: "Пов'язати пристрій",
                de: "Gerät verknüpfen", it: "Collega un dispositivo",
                es: "Vincular un dispositivo", fr: "Associer un appareil",
                pt: "Vincular um dispositivo", ar: "ربط جهاز",
                hi: "डिवाइस लिंक करें", bn: "একটি ডিভাইস লিঙ্ক করুন",
                ur: "آلہ منسلک کریں", zh: "关联设备");
            // link-opt-in-note
            Add("Your linked devices will be able to open the files on this one and control it.",
                ru: "Ваши связанные устройства смогут открывать файлы на этом устройстве и управлять им.",
                uk: "Ваші пов'язані пристрої зможуть відкривати файли на цьому пристрої та керувати ним.",
                de: "Ihre verknüpften Geräte können die Dateien auf diesem Gerät öffnen und es steuern.",
                it: "I tuoi dispositivi collegati potranno aprire i file su questo dispositivo e controllarlo.",
                es: "Tus dispositivos vinculados podrán abrir los archivos de este dispositivo y controlarlo.",
                fr: "Vos appareils associés pourront ouvrir les fichiers de cet appareil et le contrôler.",
                pt: "Seus dispositivos vinculados poderão abrir os arquivos deste dispositivo e controlá-lo.",
                ar: "ستتمكن أجهزتك المرتبطة من فتح الملفات على هذا الجهاز والتحكم فيه.",
                hi: "आपके लिंक किए गए डिवाइस इस डिवाइस पर फ़ाइलें खोल सकेंगे और इसे नियंत्रित कर सकेंगे।",
                bn: "আপনার লিঙ্ক করা ডিভাইসগুলো এই ডিভাইসের ফাইল খুলতে এবং এটি নিয়ন্ত্রণ করতে পারবে।",
                ur: "آپ کے منسلک آلات اس آلے پر فائلیں کھول سکیں گے اور اسے کنٹرول کر سکیں گے۔",
                zh: "你的已关联设备将能够打开此设备上的文件并控制它。");
            // link-qr
            Add("Scan this QR code on the new device.",
                ru: "Отсканируйте этот QR-код на новом устройстве.",
                uk: "Відскануйте цей QR-код на новому пристрої.",
                de: "Scannen Sie diesen QR-Code auf dem neuen Gerät.",
                it: "Scansiona questo codice QR sul nuovo dispositivo.",
                es: "Escanea este código QR en el nuevo dispositivo.",
                fr: "Scannez ce code QR sur le nouvel appareil.",
                pt: "Escaneie este código QR no novo dispositivo.",
                ar: "امسح رمز QR هذا على الجهاز الجديد.",
                hi: "नए डिवाइस पर इस QR कोड को स्कैन करें।",
                bn: "নতুন ডিভাইসে এই QR কোডটি স্ক্যান করুন।",
                ur: "نئے آلے پر اس QR کوڈ کو اسکین کریں۔",
                zh: "在新设备上扫描此二维码。");
            // link-file-save
            Add("Save link file",
                ru: "Сохранить файл связки", uk: "Зберегти файл зв'язки",
                de: "Verknüpfungsdatei speichern", it: "Salva file di collegamento",
                es: "Guardar archivo de vínculo", fr: "Enregistrer le fichier d'association",
                pt: "Salvar arquivo de vínculo", ar: "حفظ ملف الربط",
                hi: "लिंक फ़ाइल सहेजें", bn: "লিঙ্ক ফাইল সংরক্ষণ করুন",
                ur: "لنک فائل محفوظ کریں", zh: "保存关联文件");
            // link-file-open
            Add("Open link file",
                ru: "Открыть файл связки", uk: "Відкрити файл зв'язки",
                de: "Verknüpfungsdatei öffnen", it: "Apri file di collegamento",
                es: "Abrir archivo de vínculo", fr: "Ouvrir le fichier d'association",
                pt: "Abrir arquivo de vínculo", ar: "فتح ملف الربط",
                hi: "लिंक फ़ाइल खोलें", bn: "লিঙ্ক ফাইল খুলুন",
                ur: "لنک فائل کھولیں", zh: "打开关联文件");
            // link-sas-prompt ({deviceName} -> {0})
            Add("Add {0} to your devices?",
                ru: "Добавить {0} в ваши устройства?",
                uk: "Додати {0} до ваших пристроїв?",
                de: "{0} zu Ihren Geräten hinzufügen?",
                it: "Aggiungere {0} ai tuoi dispositivi?",
                es: "¿Añadir {0} a tus dispositivos?",
                fr: "Ajouter {0} à vos appareils ?",
                pt: "Adicionar {0} aos seus dispositivos?",
                ar: "هل تريد إضافة {0} إلى أجهزتك؟",
                hi: "क्या {0} को अपने डिवाइस में जोड़ें?",
                bn: "আপনার ডিভাইসে {0} যোগ করবেন?",
                ur: "کیا {0} کو اپنے آلات میں شامل کریں؟",
                zh: "要将 {0} 添加到你的设备吗？");
            // link-sas-code ({code} -> {0})
            Add("Check that both devices show the same 6-digit code: {0}",
                ru: "Проверьте, что на обоих устройствах один и тот же 6-значный код: {0}",
                uk: "Перевірте, що на обох пристроях однаковий 6-значний код: {0}",
                de: "Prüfen Sie, ob beide Geräte denselben 6-stelligen Code anzeigen: {0}",
                it: "Verifica che entrambi i dispositivi mostrino lo stesso codice a 6 cifre: {0}",
                es: "Comprueba que ambos dispositivos muestran el mismo código de 6 dígitos: {0}",
                fr: "Vérifiez que les deux appareils affichent le même code à 6 chiffres : {0}",
                pt: "Verifique se ambos os dispositivos mostram o mesmo código de 6 dígitos: {0}",
                ar: "تحقق من أن كلا الجهازين يعرضان نفس الرمز المكون من 6 أرقام: {0}",
                hi: "जांचें कि दोनों डिवाइस एक ही 6 अंकों का कोड दिखा रहे हैं: {0}",
                bn: "উভয় ডিভাইসে একই 6 সংখ্যার কোড দেখাচ্ছে কি না তা যাচাই করুন: {0}",
                ur: "تصدیق کریں کہ دونوں آلات پر ایک ہی 6 ہندسوں کا کوڈ دکھائی دے رہا ہے: {0}",
                zh: "请确认两台设备显示相同的 6 位代码：{0}");
            // link-confirm
            Add("Link this device",
                ru: "Связать это устройство", uk: "Пов'язати цей пристрій",
                de: "Dieses Gerät verknüpfen", it: "Collega questo dispositivo",
                es: "Vincular este dispositivo", fr: "Associer cet appareil",
                pt: "Vincular este dispositivo", ar: "ربط هذا الجهاز",
                hi: "इस डिवाइस को लिंक करें", bn: "এই ডিভাইসটি লিঙ্ক করুন",
                ur: "اس آلے کو منسلک کریں", zh: "关联此设备");
            // notice-device-added ({deviceName} -> {0})
            Add("{0} was added to your devices.",
                ru: "Устройство {0} добавлено в ваши устройства.",
                uk: "Пристрій {0} додано до ваших пристроїв.",
                de: "{0} wurde zu Ihren Geräten hinzugefügt.",
                it: "{0} è stato aggiunto ai tuoi dispositivi.",
                es: "{0} se añadió a tus dispositivos.",
                fr: "{0} a été ajouté à vos appareils.",
                pt: "{0} foi adicionado aos seus dispositivos.",
                ar: "تمت إضافة {0} إلى أجهزتك.",
                hi: "{0} को आपके डिवाइस में जोड़ा गया।",
                bn: "{0} আপনার ডিভাইসে যোগ করা হয়েছে।",
                ur: "{0} کو آپ کے آلات میں شامل کر دیا گیا۔",
                zh: "{0} 已添加到你的设备。");
            // notice-devices-added ({n} -> {0})
            Add("Added to your devices: {0}.",
                ru: "Добавлено в ваши устройства: {0}.",
                uk: "Додано до ваших пристроїв: {0}.",
                de: "Zu Ihren Geräten hinzugefügt: {0}.",
                it: "Aggiunti ai tuoi dispositivi: {0}.",
                es: "Añadidos a tus dispositivos: {0}.",
                fr: "Ajoutés à vos appareils : {0}.",
                pt: "Adicionados aos seus dispositivos: {0}.",
                ar: "تمت إضافتهم إلى أجهزتك: {0}.",
                hi: "आपके डिवाइस में जोड़े गए: {0}।",
                bn: "আপনার ডিভাইসে যোগ করা হয়েছে: {0}।",
                ur: "آپ کے آلات میں شامل کیے گئے: {0}۔",
                zh: "已添加到你的设备：{0}。");
            // notice-same-pc-joined ({program} -> {0})
            Add("{0} on this device joined your devices.",
                ru: "Программа {0} на этом устройстве присоединилась к вашим устройствам.",
                uk: "Програма {0} на цьому пристрої приєдналася до ваших пристроїв.",
                de: "{0} auf diesem Gerät ist Ihren Geräten beigetreten.",
                it: "{0} su questo dispositivo si è unito ai tuoi dispositivi.",
                es: "{0} en este dispositivo se unió a tus dispositivos.",
                fr: "{0} sur cet appareil a rejoint vos appareils.",
                pt: "{0} neste dispositivo entrou nos seus dispositivos.",
                ar: "انضم {0} على هذا الجهاز إلى أجهزتك.",
                hi: "इस डिवाइस पर {0} आपके डिवाइस में शामिल हो गया।",
                bn: "এই ডিভাইসে {0} আপনার ডিভাইসগুলোতে যুক্ত হয়েছে।",
                ur: "اس آلے پر {0} آپ کے آلات میں شامل ہو گیا۔",
                zh: "此设备上的 {0} 已加入你的设备。");
            // notice-same-pc-undo
            Add("Undo",
                ru: "Отменить", uk: "Скасувати",
                de: "Rückgängig", it: "Annulla",
                es: "Deshacer", fr: "Annuler",
                pt: "Desfazer", ar: "تراجع",
                hi: "पूर्ववत करें", bn: "পূর্বাবস্থায় ফেরান",
                ur: "کالعدم کریں", zh: "撤销");
        }
    }
}
