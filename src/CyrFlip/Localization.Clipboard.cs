namespace CyrFlip
{
    /// <summary>Clipboard tab, the history manager strip, the search window and the tray balloons.</summary>
    internal static partial class Localization
    {
        private static void AddClipboardStrings()
        {
            Add("Could not delete the clipboard history entry. Try again.",
                ru: "Не удалось удалить запись истории буфера. Повторите.",
                uk: "Не вдалося видалити запис історії буфера. Повторіть.",
                de: "Der Eintrag im Zwischenablageverlauf konnte nicht gelöscht werden. Versuchen Sie es erneut.",
                it: "Impossibile eliminare la voce della cronologia degli appunti. Riprova.",
                es: "No se pudo eliminar la entrada del historial del portapapeles. Inténtalo de nuevo.",
                fr: "Impossible de supprimer l’entrée de l’historique du presse-papiers. Réessayez.",
                pt: "Não foi possível excluir a entrada do histórico da área de transferência. Tente novamente.",
                ar: "تعذر حذف إدخال سجل الحافظة. حاول مرة أخرى.",
                hi: "क्लिपबोर्ड इतिहास की प्रविष्टि हटाई नहीं जा सकी। फिर कोशिश करें।",
                bn: "ক্লিপবোর্ড ইতিহাসের এন্ট্রি মুছে ফেলা যায়নি। আবার চেষ্টা করুন।",
                ur: "کلپ بورڈ کی تاریخ کا اندراج حذف نہیں ہو سکا۔ دوبارہ کوشش کریں۔",
                zh: "无法删除剪贴板历史记录条目。请重试。");

            // S0062: the groups of the clipboard page.
            Add("Recording",
                ru: "Запись", uk: "Запис", de: "Aufzeichnung", it: "Registrazione",
                es: "Grabación", fr: "Enregistrement", pt: "Gravação",
                ar: "التسجيل", hi: "रिकॉर्डिंग", bn: "রেকর্ডিং", ur: "ریکارڈنگ", zh: "记录");

            Add("History window",
                ru: "Окно истории", uk: "Вікно історії", de: "Verlaufsfenster", it: "Finestra della cronologia",
                es: "Ventana del historial", fr: "Fenêtre de l'historique", pt: "Janela do histórico",
                ar: "نافذة السجل", hi: "इतिहास विंडो", bn: "ইতিহাস উইন্ডো", ur: "ہسٹری ونڈو", zh: "历史窗口");

            Add("Clearing",
                ru: "Очистка", uk: "Очищення", de: "Löschen", it: "Pulizia",
                es: "Limpieza", fr: "Effacement", pt: "Limpeza",
                ar: "المسح", hi: "साफ़ करना", bn: "মুছে ফেলা", ur: "صفائی", zh: "清除");

            Add("Clipboard",
                ru: "Буфер обмена", uk: "Буфер обміну", de: "Zwischenablage", it: "Appunti",
                es: "Portapapeles", fr: "Presse-papiers", pt: "Área de transferência",
                ar: "الحافظة", hi: "क्लिपबोर्ड", bn: "ক্লিপবোর্ড", ur: "کلپ بورڈ", zh: "剪贴板");

            // S0089: the accessible name of a history cell's text edit (F2, or a right click on the text).
            Add("Edit",
                ru: "Редактировать", uk: "Редагувати", de: "Bearbeiten", it: "Modifica", es: "Editar",
                fr: "Modifier", pt: "Editar", ar: "تعديل", hi: "संपादित करें", bn: "সম্পাদনা",
                ur: "ترمیم کریں", zh: "编辑");

            Add("History is stored locally only and encrypted by Windows for your user account.",
                ru: "История хранится только локально и зашифрована средствами Windows для вашей учётной записи.",
                uk: "Історія зберігається лише локально та зашифрована засобами Windows для вашого облікового запису.",
                de: "Der Verlauf wird nur lokal gespeichert und von Windows für Ihr Benutzerkonto verschlüsselt.",
                it: "La cronologia è salvata solo in locale e cifrata da Windows per il tuo account utente.",
                es: "El historial se guarda solo localmente y Windows lo cifra para tu cuenta de usuario.",
                fr: "L'historique est stocké uniquement en local et chiffré par Windows pour votre compte utilisateur.",
                pt: "O histórico é armazenado apenas localmente e criptografado pelo Windows para a sua conta de usuário.",
                ar: "يُحفظ السجل محليًا فقط ويشفّره Windows لحساب المستخدم الخاص بك.",
                hi: "इतिहास केवल स्थानीय रूप से रखा जाता है और Windows इसे आपके उपयोगकर्ता खाते के लिए एन्क्रिप्ट करता है।",
                bn: "ইতিহাস কেবল স্থানীয়ভাবে সংরক্ষিত হয় এবং Windows এটি আপনার ব্যবহারকারী অ্যাকাউন্টের জন্য এনক্রিপ্ট করে।",
                ur: "تاریخ صرف مقامی طور پر محفوظ ہوتی ہے اور Windows اسے آپ کے صارف اکاؤنٹ کے لیے خفیہ کرتا ہے۔",
                zh: "历史仅保存在本地，并由 Windows 针对你的用户账户加密。");

            Add("Enable clipboard history",
                ru: "Включить историю буфера", uk: "Увімкнути історію буфера",
                de: "Zwischenablage-Verlauf aktivieren", it: "Attiva la cronologia degli appunti",
                es: "Activar el historial del portapapeles", fr: "Activer l'historique du presse-papiers",
                pt: "Ativar o histórico da área de transferência", ar: "تفعيل سجل الحافظة",
                hi: "क्लिपबोर्ड इतिहास चालू करें", bn: "ক্লিপবোর্ড ইতিহাস চালু করুন",
                ur: "کلپ بورڈ تاریخ آن کریں", zh: "启用剪贴板历史");

            // S0067 CU-2-06: the first enable says what is recorded and where, once, the way the
            // quick notes' notice does; CU-2-09 keeps the unbounded decision said beside the switch.
            Add("From now on CyrFlip records every text you copy into a local file on this computer. Nothing is sent anywhere.",
                ru: "С этого момента CyrFlip записывает весь копируемый текст в локальный файл на этом компьютере. Никуда он не отправляется.",
                uk: "Відтепер CyrFlip записує весь скопійований текст у локальний файл на цьому комп'ютері. Нікуди він не надсилається.",
                de: "Von jetzt an zeichnet CyrFlip jeden kopierten Text in einer lokalen Datei auf diesem Computer auf. Nirgendwohin wird er gesendet.",
                it: "Da ora CyrFlip registra ogni testo copiato in un file locale su questo computer. Non viene inviato da nessuna parte.",
                es: "Desde ahora CyrFlip registra todo el texto que copias en un archivo local de este ordenador. No se envía a ninguna parte.",
                fr: "Désormais, CyrFlip enregistre chaque texte copié dans un fichier local sur cet ordinateur. Il n'est envoyé nulle part.",
                pt: "A partir de agora, o CyrFlip registra todo o texto copiado em um arquivo local neste computador. Nada é enviado a lugar algum.",
                ar: "من الآن يسجّل CyrFlip كل نص تنسخه في ملف محلي على هذا الحاسوب. لا يُرسَل إلى أي مكان.",
                hi: "अब से CyrFlip आपके द्वारा कॉपी किया गया हर पाठ इस कंप्यूटर की एक स्थानीय फ़ाइल में रिकॉर्ड करता है। इसे कहीं नहीं भेजा जाता।",
                bn: "এখন থেকে CyrFlip আপনার কপি করা প্রতিটি লেখা এই কম্পিউটারের একটি স্থানীয় ফাইলে সংরক্ষণ করে। কোথাও পাঠানো হয় না।",
                ur: "اب سے CyrFlip آپ کے کاپی کیا ہوا ہر متن اسی کمپیوٹر کی مقامی فائل میں محفوظ کرتا ہے۔ اسے کہیں نہیں بھیجا جاتا۔",
                zh: "从现在起，CyrFlip 会将您复制的所有文本记录到这台计算机上的本地文件中。不会发送到任何地方。");

            Add("Nothing is ever trimmed: a copied password stays until you delete its entry or clear the history.",
                ru: "История не ограничена: скопированный пароль останется в ней, пока вы не удалите запись или не очистите историю.",
                uk: "Історія необмежена: скопійований пароль залишиться в ній, доки ви не видалите запис або не очистите історію.",
                de: "Der Verlauf wird nie gekürzt: Ein kopiertes Kennwort bleibt, bis Sie den Eintrag löschen oder den Verlauf leeren.",
                it: "La cronologia non ha limiti: una password copiata resta finché non elimini la voce o non svuoti la cronologia.",
                es: "El historial no se recorta nunca: una contraseña copiada queda hasta que borres esa entrada o vacíes el historial.",
                fr: "L'historique n'est jamais tronqué : un mot de passe copié y reste jusqu'à ce que vous supprimiez l'entrée ou vidiez l'historique.",
                pt: "O histórico nunca é aparado: uma senha copiada fica até você excluir a entrada ou limpar o histórico.",
                ar: "السجل لا يُقتَطع أبدًا: كلمة المرور المنسوخة تبقى حتى تحذف الإدخال أو تمسح السجل بالكامل.",
                hi: "इतिहास कभी छोटा नहीं होता: कॉपी किया गया पासवर्ड तब तक रहेगा जब तक आप उस प्रविष्टि को हटा न दें या इतिहास साफ़ न करें।",
                bn: "ইতিহাস কখনো ছাঁটা হয় না: কপি করা পাসওয়ার্ড থেকে যাবে যতক্ষণ না আপনি সেই এন্ট্রি মুছেছেন বা ইতিহাস পরিষ্কার করেছেন।",
                ur: "تاریخ کبھی مختصر نہیں ہوتی: کاپی کیا گیا پاس ورڈ وہیں رہے گا جب تک آپ اس اندراج کو حذف نہ کریں یا تاریخ صاف نہ کریں۔",
                zh: "历史永不裁剪：复制的密码会一直保留，直到您删除该条目或清空历史。");

            // S0067 CU-2-16: the strip the tray opens while the module is off names the switch that starts it.
            Add("History is off - tick \"Clipboard history\" in the tray menu to start recording.",
                ru: "История выключена - включите «История буфера» в меню трея, чтобы начать запись.",
                uk: "Історію вимкнено - увімкніть «Історія буфера» у меню трея, щоб почати запис.",
                de: "Der Verlauf ist aus - aktivieren Sie „Zwischenablage-Verlauf“ im Tray-Menü, um die Aufzeichnung zu starten.",
                it: "La cronologia è disattivata: attiva \"Cronologia appunti\" nel menu della tray per iniziare a registrare.",
                es: "El historial está desactivado: activa \"Historial del portapapeles\" en el menú de la bandeja para empezar a grabar.",
                fr: "L'historique est désactivé - activez « Historique du presse-papiers » dans le menu de la zone de notification pour commencer l'enregistrement.",
                pt: "O histórico está desligado: ative \"Histórico da área de transferência\" no menu da bandeja para começar a gravar.",
                ar: "السجل متوقف - فعّل \"سجل الحافظة\" من قائمة شريط النظام لبدء التسجيل.",
                hi: "इतिहास बंद है - रिकॉर्डिंग शुरू करने के लिए ट्रे मेनू में “क्लिपबोर्ड इतिहास” चालू करें।",
                bn: "ইতিহাস বন্ধ - রেকর্ডিং শুরু করতে ট্রে মেনুতে “ক্লিপবোর্ড ইতিহাস” চালু করুন।",
                ur: "تاریخ بند ہے - ریکارڈنگ شروع کرنے کے لیے ٹرے مینو میں \"کلپ بورڈ تاریخ\" آن کریں۔",
                zh: "历史已关闭 - 在托盘菜单中勾选“剪贴板历史”以开始记录。");

            Add("Off by default: while off, nothing is kept. When on: text only, never images or files, and nothing is trimmed.",
                ru: "Выключено по умолчанию: пока выключено, ничего не сохраняется. Когда включено: только текст, никогда не изображения и не файлы, и ничего не обрезается.",
                uk: "Вимкнено за замовчуванням: поки вимкнено, нічого не зберігається. Коли увімкнено: лише текст, ніколи не зображення чи файли, і нічого не обрізається.",
                de: "Standardmäßig aus: solange es aus ist, wird nichts gespeichert. Wenn an: nur Text, nie Bilder oder Dateien, und nichts wird gekürzt.",
                it: "Disattivato per impostazione predefinita: finché è disattivato, non si salva nulla. Quando è attivo: solo testo, mai immagini o file, e nulla viene eliminato.",
                es: "Desactivado por defecto: mientras esté desactivado, no se guarda nada. Cuando está activado: solo texto, nunca imágenes ni archivos, y nada se recorta.",
                fr: "Désactivé par défaut : tant que c'est désactivé, rien n'est conservé. Quand c'est activé : texte seulement, jamais d'images ni de fichiers, et rien n'est tronqué.",
                pt: "Desligado por padrão: enquanto estiver desligado, nada é guardado. Quando ligado: somente texto, nunca imagens ou arquivos, e nada é cortado.",
                ar: "مُعطّل افتراضيًا: طالما هو معطّل لا يُحفظ شيء. عند التفعيل: نص فقط، لا صور ولا ملفات أبدًا، ولا يُقتطع شيء.",
                hi: "डिफ़ॉल्ट रूप से बंद: जब तक यह बंद है, कुछ भी नहीं रखा जाता। चालू होने पर: केवल पाठ, कभी छवियाँ या फ़ाइलें नहीं, और कुछ भी नहीं काटा जाता।",
                bn: "ডিফল্টভাবে বন্ধ: বন্ধ থাকাকালীন কিছুই রাখা হয় না। চালু থাকলে: শুধু টেক্সট, কখনো ছবি বা ফাইল নয়, এবং কিছুই ছাঁটা হয় না।",
                ur: "پہلے سے بند: جب تک یہ بند ہے کچھ بھی محفوظ نہیں ہوتا۔ آن ہونے پر: صرف متن، کبھی تصاویر یا فائلیں نہیں، اور کچھ بھی کاٹا نہیں جاتا۔",
                zh: "默认关闭：关闭时不保存任何内容。开启时：仅文本，从不保存图片或文件，且从不修剪任何内容。");

            Add("Recording paused",
                ru: "Запись на паузе",
                uk: "Запис на паузі",
                de: "Aufzeichnung pausiert",
                it: "Registrazione in pausa",
                es: "Grabación en pausa",
                fr: "Enregistrement en pause",
                pt: "Gravação pausada",
                ar: "التسجيل متوقف مؤقتًا",
                hi: "रिकॉर्डिंग रुकी हुई है",
                bn: "রেকর্ডিং থামানো আছে",
                ur: "ریکارڈنگ رکی ہوئی ہے",
                zh: "记录已暂停");

            Add("Copy some text and it will appear here.",
                ru: "Скопируйте любой текст - он появится здесь.",
                uk: "Скопіюйте будь-який текст - він з’явиться тут.",
                de: "Kopieren Sie einen Text - er erscheint hier.",
                it: "Copia un testo e comparirà qui.",
                es: "Copia un texto y aparecerá aquí.",
                fr: "Copiez un texte et il apparaîtra ici.",
                pt: "Copie um texto e ele aparecerá aqui.",
                ar: "انسخ أي نص وسيظهر هنا.",
                hi: "कोई पाठ कॉपी करें, वह यहाँ दिखेगा।",
                bn: "কোনো লেখা কপি করুন, সেটি এখানে দেখা যাবে।",
                ur: "کوئی متن کاپی کریں، وہ یہاں نظر آئے گا۔",
                zh: "复制任意文本，它会显示在这里。");

            Add("Pause history capture",
                ru: "Приостановить захват истории", uk: "Призупинити захоплення історії",
                de: "Verlaufsaufzeichnung pausieren", it: "Sospendi la registrazione della cronologia",
                es: "Pausar la captura del historial", fr: "Suspendre la capture de l'historique",
                pt: "Pausar a captura do histórico", ar: "إيقاف تسجيل السجل مؤقتًا",
                hi: "इतिहास कैप्चर रोकें", bn: "ইতিহাস সংগ্রহ থামান",
                ur: "تاریخ محفوظ کرنا روکیں", zh: "暂停记录历史");

            Add("Temporarily stops capturing new copies without deleting saved history. Useful while handling passwords or private data.",
                ru: "Временно прекращает захват новых копирований, не удаляя уже сохранённую историю. Полезно при работе с паролями и личными данными.",
                uk: "Тимчасово зупиняє захоплення нових копій, не видаляючи збережену історію. Корисно під час роботи з паролями чи приватними даними.",
                de: "Stoppt vorübergehend die Aufzeichnung neuer Kopien, ohne den gespeicherten Verlauf zu löschen. Praktisch beim Umgang mit Kennwörtern oder privaten Daten.",
                it: "Interrompe temporaneamente la registrazione delle nuove copie senza cancellare la cronologia salvata. Utile mentre gestisci password o dati personali.",
                es: "Detiene temporalmente la captura de nuevas copias sin borrar el historial guardado. Útil cuando manejas contraseñas o datos personales.",
                fr: "Interrompt temporairement la capture des nouvelles copies sans supprimer l'historique enregistré. Pratique quand vous manipulez des mots de passe ou des données personnelles.",
                pt: "Interrompe temporariamente a captura de novas cópias sem apagar o histórico salvo. Útil ao lidar com senhas ou dados pessoais.",
                ar: "يوقف مؤقتًا تسجيل عمليات النسخ الجديدة دون حذف السجل المحفوظ. مفيد أثناء التعامل مع كلمات المرور أو البيانات الشخصية.",
                hi: "सहेजे गए इतिहास को हटाए बिना नई कॉपी दर्ज करना अस्थायी रूप से रोक देता है। पासवर्ड या निजी डेटा के साथ काम करते समय उपयोगी।",
                bn: "সংরক্ষিত ইতিহাস মুছে না ফেলেই নতুন কপি সংগ্রহ সাময়িকভাবে বন্ধ করে। পাসওয়ার্ড বা ব্যক্তিগত তথ্য নিয়ে কাজ করার সময় সুবিধাজনক।",
                ur: "محفوظ شدہ تاریخ مٹائے بغیر نئی کاپیوں کا اندراج عارضی طور پر روک دیتا ہے۔ پاس ورڈ یا ذاتی ڈیٹا کے ساتھ کام کرتے وقت مفید۔",
                zh: "暂时停止记录新的复制内容，但不删除已保存的历史。处理密码或私密数据时很有用。");

            Add("Show clipboard history on startup",
                ru: "Показывать окно менеджера буфера при запуске", uk: "Показувати менеджер буфера під час запуску",
                de: "Zwischenablage-Manager beim Start anzeigen", it: "Mostra il gestore appunti all'avvio",
                es: "Mostrar el gestor del portapapeles al iniciar",
                fr: "Afficher le gestionnaire du presse-papiers au démarrage",
                pt: "Mostrar o gerenciador da área de transferência ao iniciar",
                ar: "إظهار مدير الحافظة عند بدء التشغيل", hi: "शुरू होने पर क्लिपबोर्ड प्रबंधक दिखाएँ",
                bn: "চালু হওয়ার সময় ক্লিপবোর্ড ম্যানেজার দেখান", ur: "شروع ہونے پر کلپ بورڈ مینیجر دکھائیں",
                zh: "启动时显示剪贴板管理器");

            Add("Remembers whether the clipboard manager window is open: if you closed it, it stays closed on the next launch (history is still captured in the background).",
                ru: "Запоминает, открыто ли окно менеджера буфера: если вы его закрыли, при следующем запуске оно останется закрытым (история всё равно ведётся в фоне).",
                uk: "Запам'ятовує, чи відкрите вікно менеджера буфера: якщо ви його закрили, під час наступного запуску воно лишиться закритим (історія все одно ведеться у фоні).",
                de: "Merkt sich, ob das Fenster des Zwischenablage-Managers offen ist: Haben Sie es geschlossen, bleibt es beim nächsten Start geschlossen (der Verlauf wird trotzdem im Hintergrund geführt).",
                it: "Ricorda se la finestra del gestore appunti è aperta: se l'hai chiusa, resterà chiusa al prossimo avvio (la cronologia continua comunque in background).",
                es: "Recuerda si la ventana del gestor del portapapeles está abierta: si la cerraste, seguirá cerrada en el próximo inicio (el historial se sigue registrando en segundo plano).",
                fr: "Mémorise si la fenêtre du gestionnaire du presse-papiers est ouverte : si vous l'avez fermée, elle le restera au prochain démarrage (l'historique continue en arrière-plan).",
                pt: "Lembra se a janela do gerenciador da área de transferência está aberta: se você a fechou, ela continua fechada na próxima execução (o histórico continua sendo registrado em segundo plano).",
                ar: "يتذكّر ما إذا كانت نافذة مدير الحافظة مفتوحة: إذا أغلقتها ستبقى مغلقة عند التشغيل التالي (ويستمر تسجيل السجل في الخلفية).",
                hi: "याद रखता है कि क्लिपबोर्ड प्रबंधक की विंडो खुली है या नहीं: यदि आपने उसे बंद किया था, तो अगली बार भी बंद ही रहेगी (इतिहास फिर भी पृष्ठभूमि में दर्ज होता रहता है)।",
                bn: "ক্লিপবোর্ড ম্যানেজারের উইন্ডো খোলা আছে কি না মনে রাখে: আপনি বন্ধ করে থাকলে পরের বারও বন্ধই থাকবে (ইতিহাস তবুও ব্যাকগ্রাউন্ডে সংগ্রহ হয়)।",
                ur: "یاد رکھتا ہے کہ کلپ بورڈ مینیجر کی ونڈو کھلی ہے یا نہیں: اگر آپ نے بند کی تھی تو اگلی بار بھی بند رہے گی (تاریخ پھر بھی پس منظر میں محفوظ ہوتی رہتی ہے)۔",
                zh: "记住剪贴板管理器窗口是否打开：如果你关闭了它，下次启动时仍保持关闭（历史仍会在后台记录）。");

            Add("History window transparency:",
                ru: "Прозрачность окна истории:", uk: "Прозорість вікна історії:",
                de: "Transparenz des Verlaufsfensters:", it: "Trasparenza della finestra cronologia:",
                es: "Transparencia de la ventana del historial:", fr: "Transparence de la fenêtre d'historique :",
                pt: "Transparência da janela do histórico:", ar: "شفافية نافذة السجل:",
                hi: "इतिहास विंडो की पारदर्शिता:", bn: "ইতিহাস উইন্ডোর স্বচ্ছতা:",
                ur: "تاریخ ونڈو کی شفافیت:", zh: "历史窗口透明度：");

            Add("Sets the floating history window opacity from 78% to 100%. Applied immediately.",
                ru: "Задаёт прозрачность плавающего окна истории от 78% до 100%. Значение применяется сразу.",
                uk: "Задає прозорість плаваючого вікна історії від 78% до 100%. Застосовується одразу.",
                de: "Legt die Deckkraft des schwebenden Verlaufsfensters von 78 % bis 100 % fest. Wirkt sofort.",
                it: "Imposta l'opacità della finestra flottante della cronologia dal 78% al 100%. Si applica subito.",
                es: "Ajusta la opacidad de la ventana flotante del historial del 78% al 100%. Se aplica de inmediato.",
                fr: "Définit l'opacité de la fenêtre flottante d'historique de 78 % à 100 %. Effet immédiat.",
                pt: "Define a opacidade da janela flutuante do histórico de 78% a 100%. Aplicado imediatamente.",
                ar: "يضبط شفافية نافذة السجل العائمة من 78% إلى 100%. يُطبَّق فورًا.",
                hi: "तैरती इतिहास विंडो की अपारदर्शिता 78% से 100% तक सेट करता है। तुरंत लागू होता है।",
                bn: "ভাসমান ইতিহাস উইন্ডোর অস্বচ্ছতা 78% থেকে 100% পর্যন্ত নির্ধারণ করে। সঙ্গে সঙ্গে কার্যকর হয়।",
                ur: "تیرتی تاریخ ونڈو کی دھندلاہٹ 78% سے 100% تک مقرر کرتا ہے۔ فوراً لاگو ہوتا ہے۔",
                zh: "将浮动历史窗口的不透明度设为 78% 到 100%，立即生效。");

            Add("Search history",
                ru: "Поиск по истории", uk: "Пошук в історії", de: "Verlauf durchsuchen",
                it: "Cerca nella cronologia", es: "Buscar en el historial", fr: "Rechercher dans l'historique",
                pt: "Pesquisar no histórico", ar: "البحث في السجل", hi: "इतिहास में खोजें",
                bn: "ইতিহাসে খুঁজুন", ur: "تاریخ میں تلاش کریں", zh: "搜索历史");

            Add("Opens a separate window to search by a text fragment. Enter at least three characters to search.",
                ru: "Открывает отдельное окно поиска по фрагменту текста. Для поиска нужно ввести не менее трёх символов.",
                uk: "Відкриває окреме вікно для пошуку за фрагментом тексту. Для пошуку введіть щонайменше три символи.",
                de: "Öffnet ein eigenes Fenster für die Suche nach einem Textausschnitt. Geben Sie mindestens drei Zeichen ein.",
                it: "Apre una finestra separata per cercare un frammento di testo. Servono almeno tre caratteri.",
                es: "Abre una ventana aparte para buscar por un fragmento de texto. Escribe al menos tres caracteres.",
                fr: "Ouvre une fenêtre distincte pour rechercher un fragment de texte. Saisissez au moins trois caractères.",
                pt: "Abre uma janela separada para pesquisar por um trecho de texto. Digite pelo menos três caracteres.",
                ar: "يفتح نافذة منفصلة للبحث بجزء من النص. أدخل ثلاثة أحرف على الأقل للبحث.",
                hi: "पाठ के अंश से खोजने के लिए एक अलग विंडो खोलता है। खोज के लिए कम से कम तीन अक्षर दर्ज करें।",
                bn: "লেখার অংশ দিয়ে খোঁজার জন্য আলাদা উইন্ডো খোলে। খুঁজতে অন্তত তিনটি অক্ষর লিখুন।",
                ur: "متن کے ٹکڑے سے تلاش کے لیے الگ ونڈو کھولتا ہے۔ تلاش کے لیے کم از کم تین حروف لکھیں۔",
                zh: "打开一个独立窗口，按文本片段搜索。至少输入三个字符才能搜索。");

            Add("Clear all history",
                ru: "Очистить всю историю", uk: "Очистити всю історію", de: "Gesamten Verlauf löschen",
                it: "Cancella tutta la cronologia", es: "Borrar todo el historial",
                fr: "Effacer tout l'historique", pt: "Limpar todo o histórico",
                ar: "مسح كل السجل", hi: "पूरा इतिहास मिटाएँ", bn: "সম্পূর্ণ ইতিহাস মুছুন",
                ur: "پوری تاریخ مٹائیں", zh: "清除全部历史");

            Add("Deletes every entry from memory and the encrypted local file. This cannot be undone.",
                ru: "Удаляет все записи из памяти и зашифрованного локального файла. Это действие нельзя отменить.",
                uk: "Видаляє всі записи з пам'яті та зашифрованого локального файлу. Цю дію не можна скасувати.",
                de: "Löscht alle Einträge aus dem Speicher und der verschlüsselten lokalen Datei. Das lässt sich nicht rückgängig machen.",
                it: "Elimina tutte le voci dalla memoria e dal file locale cifrato. L'operazione non è reversibile.",
                es: "Elimina todas las entradas de la memoria y del archivo local cifrado. No se puede deshacer.",
                fr: "Supprime toutes les entrées de la mémoire et du fichier local chiffré. Action irréversible.",
                pt: "Exclui todas as entradas da memória e do arquivo local criptografado. Não é possível desfazer.",
                ar: "يحذف كل العناصر من الذاكرة ومن الملف المحلي المشفَّر. لا يمكن التراجع عن هذا الإجراء.",
                hi: "मेमोरी और एन्क्रिप्टेड स्थानीय फ़ाइल से सभी प्रविष्टियाँ हटा देता है। इसे पूर्ववत नहीं किया जा सकता।",
                bn: "মেমরি ও এনক্রিপ্ট করা স্থানীয় ফাইল থেকে সব এন্ট্রি মুছে ফেলে। এটি ফেরানো যায় না।",
                ur: "میموری اور خفیہ مقامی فائل سے تمام اندراجات حذف کر دیتا ہے۔ اسے واپس نہیں کیا جا سکتا۔",
                zh: "从内存和加密的本地文件中删除所有条目。此操作无法撤销。");

            Add("Delete all saved clipboard history?",
                ru: "Удалить всю сохранённую историю буфера?", uk: "Видалити всю збережену історію буфера?",
                de: "Den gesamten gespeicherten Zwischenablage-Verlauf löschen?",
                it: "Eliminare tutta la cronologia degli appunti salvata?",
                es: "¿Borrar todo el historial guardado del portapapeles?",
                fr: "Supprimer tout l'historique du presse-papiers enregistré ?",
                pt: "Excluir todo o histórico salvo da área de transferência?",
                ar: "هل تريد حذف كل سجل الحافظة المحفوظ؟",
                hi: "क्या सहेजा गया पूरा क्लिपबोर्ड इतिहास हटा दें?",
                bn: "সংরক্ষিত সম্পূর্ণ ক্লিপবোর্ড ইতিহাস মুছে ফেলবেন?",
                ur: "کیا محفوظ شدہ پوری کلپ بورڈ تاریخ حذف کر دی جائے؟",
                zh: "要删除全部已保存的剪贴板历史吗？");

            // ---- Search window ----
            Add("Enter at least 3 characters:",
                ru: "Введите не менее 3 символов:", uk: "Введіть щонайменше 3 символи:",
                de: "Mindestens 3 Zeichen eingeben:", it: "Inserisci almeno 3 caratteri:",
                es: "Escribe al menos 3 caracteres:", fr: "Saisissez au moins 3 caractères :",
                pt: "Digite pelo menos 3 caracteres:", ar: "أدخل 3 أحرف على الأقل:",
                hi: "कम से कम 3 अक्षर दर्ज करें:", bn: "অন্তত ৩টি অক্ষর লিখুন:",
                ur: "کم از کم 3 حروف لکھیں:", zh: "请输入至少 3 个字符：");

            Add("Enter at least 3 characters to search by text fragment.",
                ru: "Введите минимум 3 символа для поиска по части текста.",
                uk: "Введіть щонайменше 3 символи для пошуку за фрагментом тексту.",
                de: "Geben Sie mindestens 3 Zeichen ein, um nach einem Textausschnitt zu suchen.",
                it: "Inserisci almeno 3 caratteri per cercare un frammento di testo.",
                es: "Escribe al menos 3 caracteres para buscar por fragmento de texto.",
                fr: "Saisissez au moins 3 caractères pour rechercher un fragment de texte.",
                pt: "Digite pelo menos 3 caracteres para pesquisar por trecho de texto.",
                ar: "أدخل 3 أحرف على الأقل للبحث بجزء من النص.",
                hi: "पाठ के अंश से खोजने के लिए कम से कम 3 अक्षर दर्ज करें।",
                bn: "লেখার অংশ দিয়ে খুঁজতে অন্তত ৩টি অক্ষর লিখুন।",
                ur: "متن کے ٹکڑے سے تلاش کے لیے کم از کم 3 حروف لکھیں۔",
                zh: "请输入至少 3 个字符，以按文本片段搜索。");

            Add("No matches found.",
                ru: "Совпадений не найдено.", uk: "Збігів не знайдено.", de: "Keine Treffer gefunden.",
                it: "Nessuna corrispondenza trovata.", es: "No se encontraron coincidencias.",
                fr: "Aucun résultat trouvé.", pt: "Nenhuma correspondência encontrada.",
                ar: "لم يُعثر على أي تطابق.", hi: "कोई मिलान नहीं मिला।", bn: "কোনো মিল পাওয়া যায়নি।",
                ur: "کوئی مماثلت نہیں ملی۔", zh: "未找到匹配项。");

            Add("Found: {0}",
                ru: "Найдено: {0}", uk: "Знайдено: {0}", de: "Gefunden: {0}", it: "Trovati: {0}",
                es: "Encontrados: {0}", fr: "Trouvés : {0}", pt: "Encontrados: {0}",
                ar: "النتائج: {0}", hi: "मिले: {0}", bn: "পাওয়া গেছে: {0}", ur: "ملے: {0}", zh: "找到：{0}");

            Add("Text",
                ru: "Текст", uk: "Текст", de: "Text", it: "Testo", es: "Texto", fr: "Texte",
                pt: "Texto", ar: "النص", hi: "पाठ", bn: "লেখা", ur: "متن", zh: "文本");

            Add("Date",
                ru: "Дата", uk: "Дата", de: "Datum", it: "Data", es: "Fecha", fr: "Date",
                pt: "Data", ar: "التاريخ", hi: "दिनांक", bn: "তারিখ", ur: "تاریخ", zh: "日期");

            Add("Source",
                ru: "Источник", uk: "Джерело", de: "Quelle", it: "Origine", es: "Origen", fr: "Source",
                pt: "Origem", ar: "المصدر", hi: "स्रोत", bn: "উৎস", ur: "ماخذ", zh: "来源");

            // The vocabulary's name for the pin (ICON-SET action.pin): the accessible name of the history
            // strip's pin toggle, whose pinned state is carried by the control's state, not by a second word.
            Add("Pin",
                ru: "Закрепить", uk: "Закріпити", de: "Anheften", it: "Fissa", es: "Fijar", fr: "Épingler",
                pt: "Fixar", ar: "تثبيت", hi: "पिन करें", bn: "পিন করুন", ur: "پن کریں", zh: "置顶");
            Add("Close",
                ru: "Закрыть", uk: "Закрити", de: "Schließen", it: "Chiudi", es: "Cerrar", fr: "Fermer",
                pt: "Fechar", ar: "إغلاق", hi: "बंद करें", bn: "বন্ধ করুন", ur: "بند کریں", zh: "关闭");

            Add("Restore to clipboard",
                ru: "Вернуть в буфер", uk: "Повернути в буфер", de: "In die Zwischenablage zurücklegen",
                it: "Riporta negli appunti", es: "Devolver al portapapeles",
                fr: "Remettre dans le presse-papiers", pt: "Devolver à área de transferência",
                ar: "إعادة إلى الحافظة", hi: "क्लिपबोर्ड में वापस डालें",
                bn: "ক্লিপবোর্ডে ফেরত দিন", ur: "کلپ بورڈ میں واپس رکھیں", zh: "放回剪贴板");

            // ---- Tray balloons ----
            Add("Nothing selected. I flip text, not thin air - highlight something first.",
                ru: "Ничего не выделено. Я переворачиваю текст, а не воздух - сначала выделите что-нибудь.",
                uk: "Нічого не виділено. Я перевертаю текст, а не повітря - спершу виділіть щось.",
                de: "Nichts ausgewählt. Ich wandle Text um, keine Luft - markieren Sie zuerst etwas.",
                it: "Nessuna selezione. Converto testo, non aria: seleziona prima qualcosa.",
                es: "No hay nada seleccionado. Convierto texto, no aire: selecciona algo primero.",
                fr: "Rien n'est sélectionné. Je convertis du texte, pas du vide - sélectionnez d'abord quelque chose.",
                pt: "Nada selecionado. Eu converto texto, não ar - selecione algo primeiro.",
                ar: "لا يوجد تحديد. أنا أحوّل النص لا الهواء - حدّد شيئًا أولاً.",
                hi: "कुछ भी चयनित नहीं है। मैं पाठ पलटता हूँ, हवा नहीं - पहले कुछ चुनिए।",
                bn: "কিছুই নির্বাচিত নয়। আমি লেখা রূপান্তর করি, বাতাস নয় - আগে কিছু নির্বাচন করুন।",
                ur: "کچھ منتخب نہیں ہے۔ میں متن بدلتا ہوں، ہوا نہیں - پہلے کچھ منتخب کریں۔",
                zh: "没有选中任何内容。我转换的是文本，不是空气 - 请先选中一些文字。");

            Add("Couldn't read or replace the selection. The clipboard had other plans.",
                ru: "Не удалось прочитать или заменить выделение. У буфера обмена были другие планы.",
                uk: "Не вдалося прочитати або замінити виділення. У буфера обміну були інші плани.",
                de: "Die Auswahl konnte nicht gelesen oder ersetzt werden. Die Zwischenablage hatte andere Pläne.",
                it: "Impossibile leggere o sostituire la selezione. Gli appunti avevano altri programmi.",
                es: "No se pudo leer ni reemplazar la selección. El portapapeles tenía otros planes.",
                fr: "Impossible de lire ou de remplacer la sélection. Le presse-papiers avait d'autres projets.",
                pt: "Não foi possível ler ou substituir a seleção. A área de transferência tinha outros planos.",
                ar: "تعذّرت قراءة التحديد أو استبداله. يبدو أن للحافظة خططًا أخرى.",
                hi: "चयन को पढ़ा या बदला नहीं जा सका। क्लिपबोर्ड की योजनाएँ कुछ और थीं।",
                bn: "নির্বাচন পড়া বা বদলানো গেল না। ক্লিপবোর্ডের পরিকল্পনা ছিল অন্যরকম।",
                ur: "انتخاب پڑھا یا بدلا نہیں جا سکا۔ کلپ بورڈ کے ارادے کچھ اور تھے۔",
                zh: "无法读取或替换所选内容。剪贴板另有打算。");

            Add("The selection is too large to convert (over a million characters). Select a part of it.",
                ru: "Выделение слишком большое для конвертации (больше миллиона символов). Выделите часть.",
                uk: "Виділення завелике для конвертації (понад мільйон символів). Виділіть частину.",
                de: "Die Auswahl ist zu groß zum Umwandeln (mehr als eine Million Zeichen). Wählen Sie einen Teil aus.",
                it: "La selezione è troppo grande da convertire (oltre un milione di caratteri). Selezionane una parte.",
                es: "La selección es demasiado grande para convertirla (más de un millón de caracteres). Selecciona una parte.",
                fr: "La sélection est trop grande pour être convertie (plus d'un million de caractères). Sélectionnez-en une partie.",
                pt: "A seleção é grande demais para converter (mais de um milhão de caracteres). Selecione uma parte.",
                ar: "التحديد أكبر من أن يُحوَّل (أكثر من مليون حرف). حدِّد جزءًا منه.",
                hi: "चयन रूपांतरण के लिए बहुत बड़ा है (दस लाख से अधिक वर्ण)। उसका एक हिस्सा चुनें।",
                bn: "নির্বাচনটি রূপান্তরের জন্য অনেক বড় (দশ লক্ষের বেশি অক্ষর)। এর একটি অংশ নির্বাচন করুন।",
                ur: "انتخاب تبدیل کرنے کے لیے بہت بڑا ہے (دس لاکھ سے زیادہ حروف)۔ اس کا ایک حصہ منتخب کریں۔",
                zh: "所选内容太大，无法转换（超过一百万个字符）。请选择其中一部分。");

            Add("Fragment is too large for history (>128 KB).",
                ru: "Фрагмент слишком велик для истории (>128 КБ).",
                uk: "Фрагмент завеликий для історії (>128 КБ).",
                de: "Der Ausschnitt ist zu groß für den Verlauf (>128 KB).",
                it: "Il frammento è troppo grande per la cronologia (>128 KB).",
                es: "El fragmento es demasiado grande para el historial (>128 KB).",
                fr: "Le fragment est trop grand pour l'historique (>128 Ko).",
                pt: "O trecho é grande demais para o histórico (>128 KB).",
                ar: "الجزء أكبر من أن يُحفظ في السجل (أكثر من 128 كيلوبايت).",
                hi: "यह अंश इतिहास के लिए बहुत बड़ा है (>128 KB)।",
                bn: "অংশটি ইতিহাসের জন্য অনেক বড় (>১২৮ কিলোবাইট)।",
                ur: "یہ ٹکڑا تاریخ کے لیے بہت بڑا ہے (>128 کلوبائٹ)۔",
                zh: "该片段太大，无法存入历史（超过 128 KB）。");

            Add("Unreadable clipboard history records: {0}. The rest of the history is there.",
                ru: "Не прочитано записей истории буфера: {0}. Остальная история на месте.",
                uk: "Не прочитано записів історії буфера: {0}. Решта історії на місці.",
                de: "Unlesbare Einträge im Zwischenablage-Verlauf: {0}. Der übrige Verlauf ist da.",
                it: "Record della cronologia appunti illeggibili: {0}. Il resto della cronologia c'è.",
                es: "Registros ilegibles del historial del portapapeles: {0}. El resto del historial está.",
                fr: "Enregistrements illisibles de l'historique du presse-papiers : {0}. Le reste de l'historique est là.",
                pt: "Registros ilegíveis do histórico da área de transferência: {0}. O restante do histórico está lá.",
                ar: "سجلات غير مقروءة في سجل الحافظة: {0}. بقية السجل موجودة.",
                hi: "क्लिपबोर्ड इतिहास के अपठनीय रिकॉर्ड: {0}. बाकी इतिहास सुरक्षित है।",
                bn: "ক্লিপবোর্ড ইতিহাসের পড়া যায়নি এমন রেকর্ড: {0}। বাকি ইতিহাস ঠিক আছে।",
                ur: "کلپ بورڈ کی تاریخ کے ناقابلِ مطالعہ ریکارڈ: {0}۔ باقی تاریخ موجود ہے۔",
                zh: "无法读取的剪贴板历史记录：{0} 条。其余历史都在。");

            Add("The clipboard history file is in use by another program and was not deleted. Try clearing again.",
                ru: "Файл истории буфера занят другой программой, и он не удалён. Повторите очистку.",
                uk: "Файл історії буфера зайнятий іншою програмою, і його не видалено. Повторіть очищення.",
                de: "Die Verlaufsdatei der Zwischenablage wird von einem anderen Programm verwendet und wurde nicht gelöscht. Leeren Sie sie erneut.",
                it: "Il file della cronologia degli appunti è in uso da un altro programma e non è stato eliminato. Riprova a cancellare.",
                es: "El archivo del historial del portapapeles está en uso por otro programa y no se eliminó. Vuelve a borrarlo.",
                fr: "Le fichier de l'historique du presse-papiers est utilisé par un autre programme et n'a pas été supprimé. Réessayez de l'effacer.",
                pt: "O arquivo do histórico da área de transferência está em uso por outro programa e não foi excluído. Tente limpar de novo.",
                ar: "ملف سجل الحافظة قيد الاستخدام من برنامج آخر ولم يُحذف. أعد محاولة المسح.",
                hi: "क्लिपबोर्ड इतिहास फ़ाइल किसी दूसरे प्रोग्राम के उपयोग में है और हटाई नहीं गई। फिर से साफ़ करें।",
                bn: "ক্লিপবোর্ড ইতিহাসের ফাইলটি অন্য একটি প্রোগ্রাম ব্যবহার করছে, তাই মোছা হয়নি। আবার মুছে দেখুন।",
                ur: "کلپ بورڈ کی تاریخ کی فائل کسی دوسرے پروگرام کے استعمال میں ہے اور حذف نہیں ہوئی۔ دوبارہ صاف کریں۔",
                zh: "剪贴板历史文件正被其他程序占用，未能删除。请再清除一次。");

            Add("Writing to the clipboard history file failed - new entries may not survive a restart.",
                ru: "Запись в файл истории буфера не удалась - новые записи могут не сохраниться после перезапуска.",
                uk: "Запис у файл історії буфера не вдався - нові записи можуть не зберегтися після перезапуску.",
                de: "Das Schreiben in die Verlaufsdatei der Zwischenablage ist fehlgeschlagen - neue Einträge überstehen einen Neustart möglicherweise nicht.",
                it: "La scrittura nel file della cronologia degli appunti non è riuscita - le nuove voci potrebbero non sopravvivere a un riavvio.",
                es: "No se pudo escribir en el archivo del historial del portapapeles: es posible que las entradas nuevas no se conserven tras reiniciar.",
                fr: "L'écriture dans le fichier de l'historique du presse-papiers a échoué - les nouvelles entrées risquent de ne pas survivre à un redémarrage.",
                pt: "Falha ao gravar no arquivo do histórico da área de transferência - as novas entradas podem não sobreviver a uma reinicialização.",
                ar: "تعذّرت الكتابة في ملف سجل الحافظة - قد لا تبقى الإدخالات الجديدة بعد إعادة التشغيل.",
                hi: "क्लिपबोर्ड इतिहास फ़ाइल में लिखना विफल रहा - नई प्रविष्टियाँ पुनः आरंभ के बाद शायद न बचें।",
                bn: "ক্লিপবোর্ড ইতিহাসের ফাইলে লেখা যায়নি - নতুন এন্ট্রিগুলো আবার চালু করার পরে না-ও থাকতে পারে।",
                ur: "کلپ بورڈ کی تاریخ کی فائل میں لکھنا ناکام رہا - نئے اندراجات دوبارہ شروع کرنے کے بعد شاید باقی نہ رہیں۔",
                zh: "写入剪贴板历史文件失败 - 新记录在重启后可能不会保留。");

            Add("History entries not yet written to disk: {0}. They will be written while CyrFlip keeps running.",
                ru: "Записей истории ещё не записано на диск: {0}. Они будут дописаны, пока CyrFlip работает.",
                uk: "Записів історії ще не записано на диск: {0}. Їх буде дописано, поки CyrFlip працює.",
                de: "Noch nicht auf den Datenträger geschriebene Verlaufseinträge: {0}. Sie werden geschrieben, solange CyrFlip läuft.",
                it: "Voci della cronologia non ancora scritte su disco: {0}. Verranno scritte finché CyrFlip resta in esecuzione.",
                es: "Entradas del historial aún no escritas en el disco: {0}. Se escribirán mientras CyrFlip siga en ejecución.",
                fr: "Entrées de l'historique pas encore écrites sur le disque : {0}. Elles le seront tant que CyrFlip reste lancé.",
                pt: "Entradas do histórico ainda não gravadas no disco: {0}. Elas serão gravadas enquanto o CyrFlip estiver em execução.",
                ar: "إدخالات السجل التي لم تُكتب على القرص بعد: {0}. ستُكتب ما دام CyrFlip قيد التشغيل.",
                hi: "इतिहास की प्रविष्टियाँ जो अभी डिस्क पर नहीं लिखी गईं: {0}. CyrFlip चलते रहने तक वे लिख दी जाएँगी।",
                bn: "ইতিহাসের যে এন্ট্রিগুলো এখনও ডিস্কে লেখা হয়নি: {0}। CyrFlip চালু থাকলে সেগুলো লেখা হবে।",
                ur: "تاریخ کے اندراجات جو ابھی ڈسک پر نہیں لکھے گئے: {0}۔ CyrFlip چلتا رہا تو یہ لکھ دیے جائیں گے۔",
                zh: "尚未写入磁盘的历史记录：{0} 条。CyrFlip 运行期间会继续写入。");

            Add("Couldn't update Windows startup:",
                ru: "Не удалось изменить автозапуск Windows:", uk: "Не вдалося змінити автозапуск Windows:",
                de: "Der Windows-Autostart konnte nicht geändert werden:",
                it: "Impossibile modificare l'avvio automatico di Windows:",
                es: "No se pudo cambiar el inicio automático de Windows:",
                fr: "Impossible de modifier le démarrage automatique de Windows :",
                pt: "Não foi possível alterar a inicialização do Windows:",
                ar: "تعذّر تغيير بدء تشغيل Windows:", hi: "Windows स्टार्टअप बदला नहीं जा सका:",
                bn: "Windows স্টার্টআপ পরিবর্তন করা গেল না:", ur: "Windows اسٹارٹ اپ تبدیل نہیں ہو سکا:",
                zh: "无法修改 Windows 开机启动：");

            Add("History is empty.",
                ru: "История пуста.",
                uk: "Історія порожня.",
                de: "Verlauf ist leer.",
                it: "La cronologia è vuota.",
                es: "El historial está vacío.",
                fr: "L'historique est vide.",
                pt: "O histórico está vazio.",
                ar: "السجل فارغ.",
                hi: "इतिहास खाली है।",
                bn: "ইতিহাস খালি।",
                ur: "تاریخچہ خالی ہے۔",
                zh: "历史记录为空。");

            // CYRFLP-0200: Search history filters and direct paste.
            Add("Pinned only",
                ru: "Только закреплённые",
                uk: "Лише закріплені",
                de: "Nur angeheftete",
                it: "Solo fissati",
                es: "Solo fijados",
                fr: "Épinglés uniquement",
                pt: "Apenas fixados",
                ar: "المثبّتة فقط",
                hi: "केवल पिन किए गए",
                bn: "শুধু পিন করা",
                ur: "صرف پن کیے گئے",
                zh: "仅置顶");

            Add("Program:",
                ru: "Программа:",
                uk: "Програма:",
                de: "Programm:",
                it: "Programma:",
                es: "Programa:",
                fr: "Programme :",
                pt: "Programa:",
                ar: "البرنامج:",
                hi: "प्रोग्राम:",
                bn: "প্রোগ্রাম:",
                ur: "پروگرام:",
                zh: "程序：");

            Add("All programs",
                ru: "Все программы",
                uk: "Усі програми",
                de: "Alle Programme",
                it: "Tutti i programmi",
                es: "Todos los programas",
                fr: "Tous les programmes",
                pt: "Todos os programas",
                ar: "كل البرامج",
                hi: "सभी प्रोग्राम",
                bn: "সব প্রোগ্রাম",
                ur: "تمام پروگرام",
                zh: "所有程序");

            Add("No entries match the active filters.",
                ru: "Нет записей, подходящих под выбранные фильтры.",
                uk: "Немає записів, що відповідають вибраним фільтрам.",
                de: "Keine Einträge entsprechen den aktiven Filtern.",
                it: "Nessuna voce corrisponde ai filtri attivi.",
                es: "Ninguna entrada coincide con los filtros activos.",
                fr: "Aucune entrée ne correspond aux filtres actifs.",
                pt: "Nenhuma entrada corresponde aos filtros ativos.",
                ar: "لا توجد إدخالات تطابق عوامل التصفية النشطة.",
                hi: "सक्रिय फ़िल्टर से कोई प्रविष्टि मेल नहीं खाती।",
                bn: "সক্রিয় ফিল্টারের সাথে কোনো এন্ট্রি মেলেনি।",
                ur: "فعال فلٹرز سے کوئی اندراج میل نہیں کھاتا۔",
                zh: "没有条目符合当前筛选条件。");

            Add("Clear filters",
                ru: "Сбросить фильтры",
                uk: "Скинути фільтри",
                de: "Filter zurücksetzen",
                it: "Cancella filtri",
                es: "Limpiar filtros",
                fr: "Effacer les filtres",
                pt: "Limpar filtros",
                ar: "مسح عوامل التصفية",
                hi: "फ़िल्टर साफ़ करें",
                bn: "ফিল্টার মুছুন",
                ur: "فلٹرز صاف کریں",
                zh: "清除筛选");

            Add("Paste now",
                ru: "Вставить сейчас",
                uk: "Вставити зараз",
                de: "Jetzt einfügen",
                it: "Incolla ora",
                es: "Pegar ahora",
                fr: "Coller maintenant",
                pt: "Colar agora",
                ar: "لصق الآن",
                hi: "अभी पेस्ट करें",
                bn: "এখনই পেস্ট করুন",
                ur: "ابھی پیسٹ کریں",
                zh: "立即粘贴");

            Add("Paste selected item directly into previous window",
                ru: "Вставлять выбранную запись прямо в предыдущее окно",
                uk: "Вставляти вибраний запис одразу в попереднє вікно",
                de: "Ausgewählten Eintrag direkt in das vorherige Fenster einfügen",
                it: "Incolla la voce selezionata direttamente nella finestra precedente",
                es: "Pegar la entrada seleccionada directamente en la ventana anterior",
                fr: "Coller l'entrée sélectionnée directement dans la fenêtre précédente",
                pt: "Colar o item selecionado diretamente na janela anterior",
                ar: "لصق العنصر المحدد مباشرة في النافذة السابقة",
                hi: "चयनित प्रविष्टि को सीधे पिछली विंडो में पेस्ट करें",
                bn: "নির্বাচিত এন্ট্রি সরাসরি আগের উইন্ডোতে পেস্ট করুন",
                ur: "منتخب اندراج کو براہ راست پچھلی ونڈو میں پیسٹ کریں",
                zh: "将所选条目直接粘贴到上一个窗口");

            Add("When on, picking an entry in the Clipboard strip or pressing Enter in Search history hides the history window, returns focus to the previous window, keeps the plain text on the clipboard, and pastes it directly. Even when off, Shift+Enter or Paste now pastes on demand.",
                ru: "Если включено, выбор записи в окне буфера обмена или нажатие Enter в поиске по истории скрывает окно истории, возвращает фокус в предыдущее окно, оставляет обычный текст в буфере обмена и сразу вставляет его. Даже если выключено, Shift+Enter или «Вставить сейчас» вставляют по запросу.",
                uk: "Якщо увімкнено, вибір запису у вікні буфера обміну або натискання Enter у пошуку по історії приховує вікно історії, повертає фокус у попереднє вікно, залишає звичайний текст у буфері обміну та одразу вставляє його. Навіть коли вимкнено, Shift+Enter або «Вставити зараз» вставляють за запитом.",
                de: "Wenn aktiviert, blendet die Auswahl eines Eintrags im Zwischenablage-Streifen oder Enter in der Verlaufssuche das Verlaufsfenster aus, gibt den Fokus an das vorherige Fenster zurück, belässt den reinen Text in der Zwischenablage und fügt ihn direkt ein. Auch wenn ausgeschaltet, fügen Shift+Enter oder „Jetzt einfügen“ auf Wunsch ein.",
                it: "Se attivato, scegliere una voce nella striscia degli appunti o premere Invio nella ricerca nasconde la finestra della cronologia, riporta il focus alla finestra precedente, lascia il testo semplice negli appunti e lo incolla direttamente. Anche da disattivo, Shift+Enter o «Incolla ora» incollano su richiesta.",
                es: "Si está activado, elegir una entrada en la barra del portapapeles o pulsar Enter en Buscar en el historial oculta la ventana del historial, devuelve el foco a la ventana anterior, deja el texto sin formato en el portapapeles y lo pega directamente. Aunque esté desactivado, Shift+Enter o «Pegar ahora» pegan al instante.",
                fr: "Si activé, choisir une entrée dans la bande du presse-papiers ou appuyer sur Entrée dans la recherche masque la fenêtre d'historique, rend le focus à la fenêtre précédente, garde le texte brut dans le presse-papiers et le colle directement. Même désactivé, Shift+Enter ou « Coller maintenant » collent à la demande.",
                pt: "Quando ativado, escolher um item na faixa da área de transferência ou pressionar Enter na pesquisa oculta a janela do histórico, devolve o foco à janela anterior, mantém o texto simples na área de transferência e cola diretamente. Mesmo desativado, Shift+Enter ou «Colar agora» colam sob demanda.",
                ar: "عند التفعيل، يؤدي اختيار عنصر من شريط الحافظة أو الضغط على Enter في البحث إلى إخفاء نافذة السجل وإعادة التركيز إلى النافذة السابقة وإبقاء النص العادي في الحافظة ولصقه مباشرة. وحتى عند الإيقاف، يتيح Shift+Enter أو «لصق الآن» اللصق فورًا.",
                hi: "चालू होने पर, क्लिपबोर्ड पट्टी में प्रविष्टि चुनने या इतिहास खोज में Enter दबाने से इतिहास विंडो छिप जाती है, पिछली विंडो पर फ़ोकस लौटता है, सादा पाठ क्लिपबोर्ड पर रहता है और सीधे पेस्ट हो जाता है। बंद होने पर भी Shift+Enter या “अभी पेस्ट करें” तुरंत पेस्ट करते हैं।",
                bn: "চালু থাকলে ক্লিপবোর্ড পটিতে কোনো এন্ট্রি বাছাই করলে বা ইতিহাস অনুসন্ধানে Enter চাপলে ইতিহাসের উইন্ডো লুকিয়ে যায়, আগের উইন্ডোতে ফোকাস ফিরে যায়, সাধারণ লেখা ক্লিপবোর্ডে থাকে এবং সরাসরি পেস্ট হয়। বন্ধ থাকলেও Shift+Enter বা “এখনই পেস্ট করুন” দিয়ে তাৎক্ষণিক পেস্ট করা যায়।",
                ur: "آن ہونے پر کلپ بورڈ پٹی میں اندراج منتخب کرنے یا تاریخ تلاش میں Enter دبانے سے تاریخ ونڈو چھپ جاتی ہے، پچھلی ونڈو پر فوکس واپس آتا ہے، سادہ متن کلپ بورڈ پر رہتا ہے اور براہ راست پیسٹ ہو جاتا ہے۔ بند ہونے پر بھی Shift+Enter یا «ابھی پیسٹ کریں» فوری پیسٹ کرتے ہیں۔",
                zh: "开启后，在剪贴板条中选择条目或在搜索历史中按 Enter 会隐藏历史窗口、将焦点返回到上一个窗口、在剪贴板保留纯文本并直接粘贴。即使关闭，也可以通过 Shift+Enter 或“立即粘贴”按需粘贴。");

            Add("Text copied to the clipboard. The previous window is no longer available - press Ctrl+V to paste.",
                ru: "Текст скопирован в буфер обмена. Предыдущее окно больше недоступно - нажмите Ctrl+V, чтобы вставить.",
                uk: "Текст скопійовано в буфер обміну. Попереднє вікно більше недоступне - натисніть Ctrl+V, щоб вставити.",
                de: "Text in die Zwischenablage kopiert. Das vorherige Fenster ist nicht mehr verfügbar - drücken Sie Strg+V zum Einfügen.",
                it: "Testo copiato negli appunti. La finestra precedente non è più disponibile - premi Ctrl+V per incollare.",
                es: "Texto copiado al portapapeles. La ventana anterior ya no está disponible - pulsa Ctrl+V para pegar.",
                fr: "Texte copié dans le presse-papiers. La fenêtre précédente n'est plus disponible - appuyez sur Ctrl+V pour coller.",
                pt: "Texto copiado para a área de transferência. A janela anterior não está mais disponível - pressione Ctrl+V para colar.",
                ar: "تم نسخ النص إلى الحافظة. النافذة السابقة لم تعد متاحة - اضغط Ctrl+V للصق.",
                hi: "पाठ क्लिपबोर्ड पर कॉपी हो गया। पिछली विंडो अब उपलब्ध नहीं है - पेस्ट करने के लिए Ctrl+V दबाएँ।",
                bn: "লেখা ক্লিপবোর্ডে কপি হয়েছে। আগের উইন্ডোটি আর উপলব্ধ নেই - পেস্ট করতে Ctrl+V চাপুন।",
                ur: "متن کلپ بورڈ میں کاپی ہو گیا۔ پچھلی ونڈو اب دستیاب نہیں ہے - پیسٹ کرنے کے لیے Ctrl+V دبائیں۔",
                zh: "文本已复制到剪贴板。上一个窗口已不可用 - 请按 Ctrl+V 粘贴。");

            Add("Text copied to the clipboard. The previous window runs as administrator, so press Ctrl+V to paste.",
                ru: "Текст скопирован в буфер обмена. Предыдущее окно запущено от имени администратора - нажмите Ctrl+V, чтобы вставить.",
                uk: "Текст скопійовано в буфер обміну. Попереднє вікно запущено від імені адміністратора - натисніть Ctrl+V, щоб вставити.",
                de: "Text in die Zwischenablage kopiert. Das vorherige Fenster läuft als Administrator - drücken Sie Strg+V zum Einfügen.",
                it: "Testo copiato negli appunti. La finestra precedente è eseguita come amministratore - premi Ctrl+V per incollare.",
                es: "Texto copiado al portapapeles. La ventana anterior se ejecuta como administrador - pulsa Ctrl+V para pegar.",
                fr: "Texte copié dans le presse-papiers. La fenêtre précédente s'exécute en tant qu'administrateur - appuyez sur Ctrl+V pour coller.",
                pt: "Texto copiado para a área de transferência. A janela anterior está em execução como administrador - pressione Ctrl+V para colar.",
                ar: "تم نسخ النص إلى الحافظة. النافذة السابقة تعمل بصلاحية المسؤول، لذا اضغط Ctrl+V للصق.",
                hi: "पाठ क्लिपबोर्ड पर कॉपी हो गया। पिछली विंडो व्यवस्थापक के रूप में चल रही है, इसलिए पेस्ट करने के लिए Ctrl+V दबाएँ।",
                bn: "লেখা ক্লিপবোর্ডে কপি হয়েছে। আগের উইন্ডোটি প্রশাসক হিসেবে চলছে, তাই পেস্ট করতে Ctrl+V চাপুন।",
                ur: "متن کلپ بورڈ میں کاپی ہو گیا۔ پچھلی ونڈو بطور منتظم چل رہی ہے، اس لیے پیسٹ کرنے کے لیے Ctrl+V دبائیں۔",
                zh: "文本已复制到剪贴板。上一个窗口正以管理员身份运行，请按 Ctrl+V 粘贴。");

            Add("Text copied to the clipboard, but CyrFlip could not return focus to the previous window - press Ctrl+V to paste.",
                ru: "Текст скопирован в буфер обмена, но CyrFlip не смог вернуть фокус в предыдущее окно - нажмите Ctrl+V, чтобы вставить.",
                uk: "Текст скопійовано в буфер обміну, але CyrFlip не зміг повернути фокус у попереднє вікно - натисніть Ctrl+V, щоб вставити.",
                de: "Text in die Zwischenablage kopiert, aber CyrFlip konnte den Fokus nicht an das vorherige Fenster zurückgeben - drücken Sie Strg+V zum Einfügen.",
                it: "Testo copiato negli appunti, ma CyrFlip non è riuscito a riportare il focus alla finestra precedente - premi Ctrl+V per incollare.",
                es: "Texto copiado al portapapeles, pero CyrFlip no pudo devolver el foco a la ventana anterior - pulsa Ctrl+V para pegar.",
                fr: "Texte copié dans le presse-papiers, mais CyrFlip n'a pas pu rendre le focus à la fenêtre précédente - appuyez sur Ctrl+V pour coller.",
                pt: "Texto copiado para a área de transferência, mas o CyrFlip não conseguiu devolver o foco à janela anterior - pressione Ctrl+V para colar.",
                ar: "تم نسخ النص إلى الحافظة، لكن تعذر على CyrFlip إعادة التركيز إلى النافذة السابقة - اضغط Ctrl+V للصق.",
                hi: "पाठ क्लिपबोर्ड पर कॉपी हो गया, लेकिन CyrFlip पिछली विंडो पर फ़ोकस नहीं लौटा सका - पेस्ट करने के लिए Ctrl+V दबाएँ।",
                bn: "লেখা ক্লিপবোর্ডে কপি হয়েছে, কিন্তু CyrFlip আগের উইন্ডোতে ফোকাস ফেরাতে পারেনি - পেস্ট করতে Ctrl+V চাপুন।",
                ur: "متن کلپ بورڈ میں کاپی ہو گیا، لیکن CyrFlip پچھلی ونڈو پر فوکس واپس نہیں لا سکا - پیسٹ کرنے کے لیے Ctrl+V دبائیں۔",
                zh: "文本已复制到剪贴板，但 CyrFlip 无法将焦点返回到上一个窗口 - 请按 Ctrl+V 粘贴。");

            Add("Text copied to the clipboard, but the previous window blocked direct paste - press Ctrl+V to paste.",
                ru: "Текст скопирован в буфер обмена, но предыдущее окно заблокировало прямую вставку - нажмите Ctrl+V, чтобы вставить.",
                uk: "Текст скопійовано в буфер обміну, але попереднє вікно заблокувало пряму вставку - натисніть Ctrl+V, щоб вставити.",
                de: "Text in die Zwischenablage kopiert, aber das vorherige Fenster hat das direkte Einfügen blockiert - drücken Sie Strg+V zum Einfügen.",
                it: "Testo copiato negli appunti, ma la finestra precedente ha bloccato l'incolla diretto - premi Ctrl+V per incollare.",
                es: "Texto copiado al portapapeles, pero la ventana anterior bloqueó el pegado directo - pulsa Ctrl+V para pegar.",
                fr: "Texte copié dans le presse-papiers, mais la fenêtre précédente a bloqué le collage direct - appuyez sur Ctrl+V pour coller.",
                pt: "Texto copiado para a área de transferência, mas a janela anterior bloqueou a colagem direta - pressione Ctrl+V para colar.",
                ar: "تم نسخ النص إلى الحافظة، لكن النافذة السابقة منعت اللصق المباشر - اضغط Ctrl+V للصق.",
                hi: "पाठ क्लिपबोर्ड पर कॉपी हो गया, लेकिन पिछली विंडो ने सीधा पेस्ट रोक दिया - पेस्ट करने के लिए Ctrl+V दबाएँ।",
                bn: "লেখা ক্লিপবোর্ডে কপি হয়েছে, কিন্তু আগের উইন্ডোটি সরাসরি পেস্ট আটকে দিয়েছে - পেস্ট করতে Ctrl+V চাপুন।",
                ur: "متن کلپ بورڈ میں کاپی ہو گیا، لیکن پچھلی ونڈو نے براہ راست پیسٹ روک دیا - پیسٹ کرنے کے لیے Ctrl+V دبائیں۔",
                zh: "文本已复制到剪贴板，但上一个窗口阻止了直接粘贴 - 请按 Ctrl+V 粘贴。");

            Add("Text copied to the clipboard. Another clipboard action is still running - press Ctrl+V to paste.",
                ru: "Текст скопирован в буфер обмена. Другое действие с буфером ещё выполняется - нажмите Ctrl+V, чтобы вставить.",
                uk: "Текст скопійовано в буфер обміну. Інша дія з буфером ще виконується - натисніть Ctrl+V, щоб вставити.",
                de: "Text in die Zwischenablage kopiert. Eine andere Zwischenablage-Aktion läuft noch - drücken Sie Strg+V zum Einfügen.",
                it: "Testo copiato negli appunti. Un'altra operazione sugli appunti è ancora in corso - premi Ctrl+V per incollare.",
                es: "Texto copiado al portapapeles. Otra acción del portapapeles sigue en curso - pulsa Ctrl+V para pegar.",
                fr: "Texte copié dans le presse-papiers. Une autre action sur le presse-papiers est encore en cours - appuyez sur Ctrl+V pour coller.",
                pt: "Texto copiado para a área de transferência. Outra ação da área de transferência ainda está em andamento - pressione Ctrl+V para colar.",
                ar: "تم نسخ النص إلى الحافظة. لا يزال هناك إجراء آخر للحافظة قيد التشغيل - اضغط Ctrl+V للصق.",
                hi: "पाठ क्लिपबोर्ड पर कॉपी हो गया। क्लिपबोर्ड की एक अन्य क्रिया अभी चल रही है - पेस्ट करने के लिए Ctrl+V दबाएँ।",
                bn: "লেখা ক্লিপবোর্ডে কপি হয়েছে। ক্লিপবোর্ডের আরেকটি কাজ এখনও চলছে - পেস্ট করতে Ctrl+V চাপুন।",
                ur: "متن کلپ بورڈ میں کاپی ہو گیا۔ کلپ بورڈ کا ایک اور عمل ابھی جاری ہے - پیسٹ کرنے کے لیے Ctrl+V دبائیں۔",
                zh: "文本已复制到剪贴板。另一项剪贴板操作仍在进行中 - 请按 Ctrl+V 粘贴。");
        }
    }
}
