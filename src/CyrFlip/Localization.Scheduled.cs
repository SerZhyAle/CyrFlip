namespace CyrFlip
{
    /// <summary>
    /// Localization strings of CyrFlip's ways into the scheduled file operations (CYRFLP-0254): the settings group,
    /// the tray items, the chord and the balloons. The manager, journal and editor windows carry the shared
    /// library's own strings. All 13 languages are authored with the strings.
    /// </summary>
    internal static partial class Localization
    {
        private static void AddScheduledStrings()
        {
            Add("Scheduled file operations",
                ru: "Файловые операции по расписанию", uk: "Файлові операції за розкладом", de: "Geplante Dateivorgänge", it: "Operazioni sui file pianificate",
                es: "Operaciones de archivos programadas", fr: "Opérations de fichiers planifiées", pt: "Operações de arquivos agendadas", ar: "عمليات الملفات المجدولة",
                hi: "निर्धारित फ़ाइल कार्य", bn: "নির্ধারিত ফাইল অপারেশন", ur: "شیڈول شدہ فائل آپریشنز", zh: "计划的文件操作");

            Add("Run scheduled file operations",
                ru: "Выполнять файловые операции по расписанию", uk: "Виконувати файлові операції за розкладом", de: "Geplante Dateivorgänge ausführen", it: "Esegui le operazioni sui file pianificate",
                es: "Ejecutar operaciones de archivos programadas", fr: "Exécuter les opérations de fichiers planifiées", pt: "Executar operações de arquivos agendadas", ar: "تشغيل عمليات الملفات المجدولة",
                hi: "निर्धारित फ़ाइल कार्य चलाएँ", bn: "নির্ধারিত ফাইল অপারেশন চালান", ur: "شیڈول شدہ فائل آپریشنز چلائیں", zh: "运行计划的文件操作");

            Add("Copy, move, delete, archive and back up folders on a schedule while CyrFlip runs.",
                ru: "Копирует, перемещает, удаляет, архивирует и сохраняет в резервную копию папки по расписанию, пока работает CyrFlip.", uk: "Копіює, переміщує, видаляє, архівує та резервує папки за розкладом, поки працює CyrFlip.", de: "Kopiert, verschiebt, löscht, archiviert und sichert Ordner nach Zeitplan, solange CyrFlip läuft.", it: "Copia, sposta, elimina, archivia ed esegue il backup delle cartelle secondo una pianificazione mentre CyrFlip è in esecuzione.",
                es: "Copia, mueve, elimina, archiva y hace copias de seguridad de carpetas según una programación mientras CyrFlip se ejecuta.", fr: "Copie, déplace, supprime, archive et sauvegarde des dossiers selon un planning tant que CyrFlip fonctionne.", pt: "Copia, move, exclui, arquiva e faz backup de pastas conforme um agendamento enquanto o CyrFlip está em execução.", ar: "ينسخ المجلدات وينقلها ويحذفها ويؤرشفها وينسخها احتياطيًا وفق جدول أثناء تشغيل CyrFlip.",
                hi: "CyrFlip चलते समय फ़ोल्डरों को समय-सारणी पर कॉपी, स्थानांतरित, हटाता, संग्रहित और बैकअप करता है।", bn: "CyrFlip চলার সময় সময়সূচি অনুযায়ী ফোল্ডার কপি, সরানো, মুছে ফেলা, আর্কাইভ ও ব্যাকআপ করে।", ur: "CyrFlip چلنے کے دوران فولڈرز کو شیڈول کے مطابق کاپی، منتقل، حذف، آرکائیو اور بیک اپ کرتا ہے۔", zh: "在 CyrFlip 运行期间按计划复制、移动、删除、归档和备份文件夹。");

            Add("The list and windows are the same as in Fast Media Sorter.",
                ru: "Список и окна те же, что у Fast Media Sorter.", uk: "Список і вікна ті самі, що й у Fast Media Sorter.", de: "Liste und Fenster sind dieselben wie in Fast Media Sorter.", it: "L'elenco e le finestre sono gli stessi di Fast Media Sorter.",
                es: "La lista y las ventanas son las mismas que en Fast Media Sorter.", fr: "La liste et les fenêtres sont les mêmes que dans Fast Media Sorter.", pt: "A lista e as janelas são as mesmas do Fast Media Sorter.", ar: "القائمة والنوافذ هي نفسها كما في Fast Media Sorter.",
                hi: "सूची और विंडो वही हैं जो Fast Media Sorter में हैं।", bn: "তালিকা ও উইন্ডো Fast Media Sorter-এর মতোই।", ur: "فہرست اور ونڈوز وہی ہیں جو Fast Media Sorter میں ہیں۔", zh: "列表和窗口与 Fast Media Sorter 相同。");

            Add("The shared list is stored in this folder:",
                ru: "Общий список хранится в папке:", uk: "Спільний список зберігається в папці:", de: "Die gemeinsame Liste liegt in diesem Ordner:", it: "L'elenco condiviso si trova in questa cartella:",
                es: "La lista compartida se guarda en esta carpeta:", fr: "La liste partagée est enregistrée dans ce dossier :", pt: "A lista compartilhada fica nesta pasta:", ar: "تُحفظ القائمة المشتركة في هذا المجلد:",
                hi: "साझा सूची इस फ़ोल्डर में रहती है:", bn: "শেয়ার করা তালিকা এই ফোল্ডারে থাকে:", ur: "مشترکہ فہرست اس فولڈر میں محفوظ ہے:", zh: "共享列表保存在此文件夹中：");

            Add("While off, CyrFlip starts no scheduler and never reads the list.",
                ru: "Пока выключено, CyrFlip не запускает планировщик и не читает список.", uk: "Поки вимкнено, CyrFlip не запускає планувальник і не читає список.", de: "Solange es aus ist, startet CyrFlip keinen Planer und liest die Liste nie.", it: "Quando è disattivato, CyrFlip non avvia alcuno scheduler e non legge mai l'elenco.",
                es: "Mientras está desactivado, CyrFlip no inicia ningún programador y nunca lee la lista.", fr: "Désactivé, CyrFlip ne démarre aucun planificateur et ne lit jamais la liste.", pt: "Desativado, o CyrFlip não inicia nenhum agendador e nunca lê a lista.", ar: "عند الإيقاف لا يشغّل CyrFlip أي مجدول ولا يقرأ القائمة أبدًا.",
                hi: "बंद रहने पर CyrFlip कोई शेड्यूलर शुरू नहीं करता और सूची कभी नहीं पढ़ता।", bn: "বন্ধ থাকলে CyrFlip কোনো শিডিউলার চালু করে না এবং তালিকা কখনো পড়ে না।", ur: "بند ہونے پر CyrFlip کوئی شیڈولر شروع نہیں کرتا اور فہرست کبھی نہیں پڑھتا۔", zh: "关闭时，CyrFlip 不启动任何调度程序，也从不读取该列表。");

            Add("Scheduled operations",
                ru: "Операции по расписанию", uk: "Операції за розкладом", de: "Geplante Vorgänge", it: "Operazioni pianificate",
                es: "Operaciones programadas", fr: "Opérations planifiées", pt: "Operações agendadas", ar: "العمليات المجدولة",
                hi: "निर्धारित कार्य", bn: "নির্ধারিত অপারেশন", ur: "شیڈول شدہ آپریشنز", zh: "计划的操作");

            Add("scheduled operations",
                ru: "операции по расписанию", uk: "операції за розкладом", de: "geplante Vorgänge", it: "operazioni pianificate",
                es: "operaciones programadas", fr: "opérations planifiées", pt: "operações agendadas", ar: "العمليات المجدولة",
                hi: "निर्धारित कार्य", bn: "নির্ধারিত অপারেশন", ur: "شیڈول شدہ آپریشنز", zh: "计划的操作");

            Add("Scheduled operations history",
                ru: "Журнал операций по расписанию", uk: "Журнал операцій за розкладом", de: "Protokoll der geplanten Vorgänge", it: "Registro delle operazioni pianificate",
                es: "Registro de operaciones programadas", fr: "Journal des opérations planifiées", pt: "Registro de operações agendadas", ar: "سجل العمليات المجدولة",
                hi: "निर्धारित कार्यों का लॉग", bn: "নির্ধারিত অপারেশনের লগ", ur: "شیڈول شدہ آپریشنز کا لاگ", zh: "计划操作日志");

            Add("Open scheduled operations",
                ru: "Открыть операции по расписанию", uk: "Відкрити операції за розкладом", de: "Geplante Vorgänge öffnen", it: "Apri le operazioni pianificate",
                es: "Abrir operaciones programadas", fr: "Ouvrir les opérations planifiées", pt: "Abrir operações agendadas", ar: "فتح العمليات المجدولة",
                hi: "निर्धारित कार्य खोलें", bn: "নির্ধারিত অপারেশন খুলুন", ur: "شیڈول شدہ آپریشنز کھولیں", zh: "打开计划的操作");

            Add("Open the history",
                ru: "Открыть журнал", uk: "Відкрити журнал", de: "Protokoll öffnen", it: "Apri il registro",
                es: "Abrir el registro", fr: "Ouvrir le journal", pt: "Abrir o registro", ar: "فتح السجل",
                hi: "लॉग खोलें", bn: "লগ খুলুন", ur: "لاگ کھولیں", zh: "打开日志");

            Add("Opens the scheduled operations window from anywhere.",
                ru: "Открывает окно операций по расписанию из любой программы.", uk: "Відкриває вікно операцій за розкладом з будь-якої програми.",
                de: "Öffnet das Fenster der geplanten Vorgänge von überall aus.", it: "Apre la finestra delle operazioni pianificate da qualsiasi punto.",
                es: "Abre la ventana de operaciones programadas desde cualquier lugar.", fr: "Ouvre la fenêtre des opérations planifiées depuis n'importe où.",
                pt: "Abre a janela de operações agendadas de qualquer lugar.", ar: "يفتح نافذة العمليات المجدولة من أي مكان.",
                hi: "कहीं से भी निर्धारित कार्यों की विंडो खोलता है।", bn: "যেকোনো জায়গা থেকে নির্ধারিত অপারেশনের উইন্ডো খোলে।",
                ur: "کہیں سے بھی شیڈول شدہ آپریشنز کی ونڈو کھولتا ہے۔", zh: "从任何位置打开计划操作窗口。");

            Add("Set the scheduled operations shortcut",
                ru: "Задать сочетание для операций по расписанию", uk: "Задати гарячу клавішу для операцій за розкладом", de: "Tastenkürzel für geplante Vorgänge festlegen", it: "Imposta la scorciatoia delle operazioni pianificate",
                es: "Definir el atajo de las operaciones programadas", fr: "Définir le raccourci des opérations planifiées", pt: "Definir o atalho das operações agendadas", ar: "تعيين اختصار العمليات المجدولة",
                hi: "निर्धारित कार्यों का शॉर्टकट सेट करें", bn: "নির্ধারিত অপারেশনের শর্টকাট সেট করুন", ur: "شیڈول شدہ آپریشنز کا شارٹ کٹ مقرر کریں", zh: "设置计划操作的快捷键");

            Add("FileDO is not installed, so filling free space, backups and restoring them cannot run.",
                ru: "FileDO не установлен, поэтому заполнение свободного места, резервные копии и восстановление из них не выполняются.", uk: "FileDO не встановлено, тому заповнення вільного місця, резервні копії та відновлення з них не виконуються.", de: "FileDO ist nicht installiert, daher laufen das Füllen des freien Speichers, Sicherungen und deren Wiederherstellung nicht.", it: "FileDO non è installato, quindi il riempimento dello spazio libero, i backup e il loro ripristino non possono essere eseguiti.",
                es: "FileDO no está instalado, así que no se pueden ejecutar el llenado del espacio libre, las copias de seguridad ni su restauración.", fr: "FileDO n'est pas installé : le remplissage de l'espace libre, les sauvegardes et leur restauration ne peuvent pas s'exécuter.", pt: "O FileDO não está instalado, por isso o preenchimento do espaço livre, os backups e a restauração deles não podem ser executados.", ar: "لم يتم تثبيت FileDO، لذلك لا يمكن تشغيل ملء المساحة الحرة والنسخ الاحتياطي واستعادته.",
                hi: "FileDO इंस्टॉल नहीं है, इसलिए खाली जगह भरना, बैकअप और उनसे पुनर्स्थापना नहीं चल सकते।", bn: "FileDO ইনস্টল করা নেই, তাই খালি জায়গা পূরণ, ব্যাকআপ এবং তা থেকে পুনরুদ্ধার চালানো যায় না।", ur: "FileDO انسٹال نہیں ہے، اس لیے خالی جگہ بھرنا، بیک اپ اور ان سے بحالی نہیں چل سکتی۔", zh: "未安装 FileDO，因此无法运行填充可用空间、备份以及从备份还原。");

            Add("Install it with: winget install SerZhyAle.FileDO - or download it.",
                ru: "Установите его командой winget install SerZhyAle.FileDO или скачайте.", uk: "Встановіть його командою winget install SerZhyAle.FileDO або завантажте.", de: "Installieren Sie es mit: winget install SerZhyAle.FileDO - oder laden Sie es herunter.", it: "Installalo con: winget install SerZhyAle.FileDO - oppure scaricalo.",
                es: "Instálalo con: winget install SerZhyAle.FileDO - o descárgalo.", fr: "Installez-le avec : winget install SerZhyAle.FileDO - ou téléchargez-le.", pt: "Instale-o com: winget install SerZhyAle.FileDO - ou baixe-o.", ar: "ثبّته بالأمر: winget install SerZhyAle.FileDO - أو نزّله.",
                hi: "इसे इस कमांड से इंस्टॉल करें: winget install SerZhyAle.FileDO - या डाउनलोड करें।", bn: "এই কমান্ডে ইনস্টল করুন: winget install SerZhyAle.FileDO - অথবা ডাউনলোড করুন।", ur: "اسے اس کمانڈ سے انسٹال کریں: winget install SerZhyAle.FileDO - یا ڈاؤن لوڈ کریں۔", zh: "请使用以下命令安装：winget install SerZhyAle.FileDO - 或下载安装。");

            Add("Download FileDO",
                ru: "Скачать FileDO", uk: "Завантажити FileDO", de: "FileDO herunterladen", it: "Scarica FileDO",
                es: "Descargar FileDO", fr: "Télécharger FileDO", pt: "Baixar FileDO", ar: "تنزيل FileDO",
                hi: "FileDO डाउनलोड करें", bn: "FileDO ডাউনলোড করুন", ur: "FileDO ڈاؤن لوڈ کریں", zh: "下载 FileDO");

            Add("Scheduled operations are off. Turn them on in Settings, on the Quick launch page.",
                ru: "Операции по расписанию выключены. Включите их в настройках, на странице «Быстрый запуск».",
                uk: "Операції за розкладом вимкнено. Увімкніть їх у налаштуваннях, на сторінці «Швидкий запуск».",
                de: "Geplante Vorgänge sind aus. Schalten Sie sie in den Einstellungen auf der Seite „Schnellstart“ ein.",
                it: "Le operazioni pianificate sono disattivate. Attivale nelle Impostazioni, nella pagina Avvio rapido.",
                es: "Las operaciones programadas están desactivadas. Actívalas en Configuración, en la página Inicio rápido.",
                fr: "Les opérations planifiées sont désactivées. Activez-les dans les Paramètres, page Lancement rapide.",
                pt: "As operações agendadas estão desativadas. Ative-as nas Configurações, na página Inicialização rápida.",
                ar: "العمليات المجدولة متوقفة. شغّلها من الإعدادات في صفحة التشغيل السريع.",
                hi: "निर्धारित कार्य बंद हैं। इन्हें सेटिंग्स में त्वरित लॉन्च पेज पर चालू करें।",
                bn: "নির্ধারিত অপারেশন বন্ধ আছে। সেটিংসে দ্রুত চালু পৃষ্ঠায় এগুলো চালু করুন।",
                ur: "شیڈول شدہ آپریشنز بند ہیں۔ انہیں ترتیبات میں فوری آغاز کے صفحے پر آن کریں۔",
                zh: "计划的操作已关闭。请在设置的“快速启动”页面中打开。");

            Add("The scheduled operations window could not be opened. The details are in the log.",
                ru: "Не удалось открыть окно операций по расписанию. Подробности - в журнале.",
                uk: "Не вдалося відкрити вікно операцій за розкладом. Подробиці - в журналі.",
                de: "Das Fenster der geplanten Vorgänge konnte nicht geöffnet werden. Details stehen im Protokoll.",
                it: "Impossibile aprire la finestra delle operazioni pianificate. I dettagli sono nel registro.",
                es: "No se pudo abrir la ventana de operaciones programadas. Los detalles están en el registro.",
                fr: "Impossible d'ouvrir la fenêtre des opérations planifiées. Les détails sont dans le journal.",
                pt: "Não foi possível abrir a janela de operações agendadas. Os detalhes estão no registro.",
                ar: "تعذّر فتح نافذة العمليات المجدولة. التفاصيل في السجل.",
                hi: "निर्धारित कार्यों की विंडो नहीं खुल सकी। विवरण लॉग में है।",
                bn: "নির্ধারিত অপারেশনের উইন্ডো খোলা যায়নি। বিস্তারিত লগে আছে।",
                ur: "شیڈول شدہ آپریشنز کی ونڈو نہیں کھل سکی۔ تفصیلات لاگ میں ہیں۔",
                zh: "无法打开计划操作窗口。详细信息见日志。");

            // Remote schedule requester UI & consent (CYRFLP-0270, DEVICE-EXCHANGE 1.15 item FU / 1.39 item IH)
            Add("Remote schedules...",
                ru: "Расписания на другом устройстве...",uk: "Віддалені розклади...", de: "Entfernte Zeitpläne...", it: "Pianificazioni remote...",
                es: "Programaciones remotas...", fr: "Plannings distants...", pt: "Agendamentos remotos...", ar: "الجداول البعيدة...",
                hi: "दूरस्थ शेड्यूल...", bn: "দূরবর্তী সময়সূচি...", ur: "ریموٹ شیڈولز...", zh: "远程计划...");

            Add("List, edit, run, pause, delete and view history of schedules on another online device of your exchange account.",
                ru: "Просмотр, изменение, запуск, пауза, удаление и история расписаний на другом устройстве вашего аккаунта обмена в сети.",
                uk: "Перегляд, змінення, запуск, пауза, видалення та історія розкладів на іншому пристрої вашого акаунта обміну в мережі.",
                de: "Zeitpläne auf einem anderen Online-Gerät Ihres Austauschkonto anzeigen, bearbeiten, ausführen, pausieren, löschen und deren Verlauf ansehen.",
                it: "Elenca, modifica, esegui, metti in pausa, elimina e visualizza la cronologia delle pianificazioni su un altro dispositivo online del tuo account di scambio.",
                es: "Lista, edita, ejecuta, pausa, elimina y consulta el historial de las programaciones en otro dispositivo en línea de tu cuenta de intercambio.",
                fr: "Affiche, modifie, exécute, met en pause, supprime et consulte l'historique des plannings sur un autre appareil en ligne de votre compte d'échange.",
                pt: "Lista, edita, executa, pausa, exclui e vê o histórico dos agendamentos em outro dispositivo online da sua conta de troca.",
                ar: "اعرض الجداول وحرّرها وشغّلها وأوقفها مؤقتًا واحذفها واعرض سجلها على جهاز آخر متصل في حساب التبادل الخاص بك.",
                hi: "अपने एक्सचेंज खाते के किसी अन्य ऑनलाइन डिवाइस पर शेड्यूल सूचीबद्ध, संपादित, चलाने, रोकने, हटाने और इतिहास देखने की सुविधा।",
                bn: "আপনার এক্সচেঞ্জ অ্যাকাউন্টের অন্য কোনো অনলাইন ডিভাইসের সময়সূচি তালিকাভুক্ত, সম্পাদনা, চালানো, বিরতি, মুছে ফেলা ও ইতিহাস দেখুন।",
                ur: "اپنے ایکسچینج اکاؤنٹ کے کسی دوسرے آن لائن ڈیوائس پر شیڈولز کی فہرست، ترمیم، چلانا، روکنا، حذف کرنا اور ہسٹری دیکھیں۔",
                zh: "查看、编辑、运行、暂停、删除交换账户中其他在线设备上的计划及其历史记录。");

            Add("Requests to manage schedules from other devices",
                ru: "Запросы на управление расписаниями с других устройств",
                uk: "Запити на керування розкладами з інших пристроїв",
                de: "Anfragen zur Zeitplanverwaltung von anderen Geräten",
                it: "Richieste di gestione delle pianificazioni da altri dispositivi",
                es: "Solicitudes para gestionar programaciones desde otros dispositivos",
                fr: "Demandes de gestion des plannings depuis d'autres appareils",
                pt: "Pedidos para gerenciar agendamentos de outros dispositivos",
                ar: "طلبات إدارة الجداول من الأجهزة الأخرى",
                hi: "अन्य डिवाइसों से शेड्यूल प्रबंधित करने के अनुरोध",
                bn: "অন্যান্য ডিভাইস থেকে সময়সূচি পরিচালনার অনুরোধ",
                ur: "دوسرے ڈیوائسز سے شیڈولز کا انتظام کرنے کی درخواستیں",
                zh: "来自其他设备的计划管理请求");

            Add("Decides what CyrFlip does when another device of your exchange account asks to change or run scheduled operations here.",
                ru: "Определяет, что делает CyrFlip, когда другое устройство вашего аккаунта обмена просит изменить или запустить операции по расписанию на этом компьютере.",
                uk: "Визначає, що робить CyrFlip, коли інший пристрій вашого акаунта обміну просить змінити або запустити операції за розкладом на цьому комп'ютері.",
                de: "Legt fest, was CyrFlip tut, wenn ein anderes Gerät Ihres Austauschkontos geplante Vorgänge auf diesem Computer ändern oder starten möchte.",
                it: "Decide cosa fa CyrFlip quando un altro dispositivo del tuo account di scambio chiede di modificare o eseguire operazioni pianificate su questo computer.",
                es: "Decide qué hace CyrFlip cuando otro dispositivo de tu cuenta de intercambio pide cambiar o ejecutar operaciones programadas en este equipo.",
                fr: "Détermine ce que fait CyrFlip lorsqu'un autre appareil de votre compte d'échange demande à modifier ou exécuter des opérations planifiées sur cet ordinateur.",
                pt: "Define o que o CyrFlip faz quando outro dispositivo da sua conta de troca pede para alterar ou executar operações agendadas neste computador.",
                ar: "يحدد ما يفعله CyrFlip عندما يطلب جهاز آخر في حساب التبادل تغيير العمليات المجدولة أو تشغيلها على هذا الكمبيوتر.",
                hi: "तय करता है कि जब आपके एक्सचेंज खाते का कोई अन्य डिवाइस इस कंप्यूटर पर निर्धारित कार्य बदलने या चलाने को कहे तो CyrFlip क्या करे।",
                bn: "আপনার এক্সচেঞ্জ অ্যাকাউন্টের অন্য কোনো ডিভাইস এই কম্পিউটারে নির্ধারিত অপারেশন পরিবর্তন বা চালাতে চাইলে CyrFlip কী করবে তা নির্ধারণ করে।",
                ur: "طے کرتا ہے کہ جب آپ کے ایکسچینج اکاؤنٹ کا کوئی دوسرا ڈیوائس اس کمپیوٹر پر شیڈول شدہ آپریشنز بدلنے یا چلانے کو کہے تو CyrFlip کیا کرے۔",
                zh: "决定当交换账户中的其他设备请求更改或运行此计算机上的计划操作时，CyrFlip 应如何处理。");

            Add("Ask every time",
                ru: "Спрашивать каждый раз", uk: "Запитувати щоразу", de: "Jedes Mal fragen", it: "Chiedi ogni volta",
                es: "Preguntar cada vez", fr: "Demander à chaque fois", pt: "Perguntar sempre", ar: "اسأل في كل مرة",
                hi: "हर बार पूछें", bn: "প্রতিবার জিজ্ঞাসা করুন", ur: "ہر بار پوچھیں", zh: "每次询问");

            Add("Never allow",
                ru: "Никогда не разрешать", uk: "Ніколи не дозволяти", de: "Nie erlauben", it: "Non consentire mai",
                es: "No permitir nunca", fr: "Ne jamais autoriser", pt: "Nunca permitir", ar: "عدم السماح أبدًا",
                hi: "कभी अनुमति न दें", bn: "কখনও অনুমতি দেবেন না", ur: "کبھی اجازت نہ دیں", zh: "从不允许");

            // DEVICE-EXCHANGE 1.15 item FU: the eight refusal rows (EN/RU/UK verbatim from the contract)
            Add("The other device is not available right now. A schedule can be asked of it only while it is online.",
                ru: "Другое устройство сейчас недоступно. Расписание можно запросить у него, только пока оно в сети.",
                uk: "Інший пристрій зараз недоступний. Розклад можна запросити в нього, лише поки він у мережі.",
                de: "Das andere Gerät ist gerade nicht erreichbar. Ein Zeitplan kann nur abgefragt werden, solange es online ist.",
                it: "L'altro dispositivo non è disponibile in questo momento. Una pianificazione può essere richiesta solo mentre è online.",
                es: "El otro dispositivo no está disponible ahora. Solo se puede consultar una programación mientras está en línea.",
                fr: "L'autre appareil n'est pas disponible pour le moment. Un planning ne peut lui être demandé que lorsqu'il est en ligne.",
                pt: "O outro dispositivo não está disponível agora. Um agendamento só pode ser solicitado enquanto ele estiver online.",
                ar: "الجهاز الآخر غير متاح الآن. لا يمكن طلب الجدول منه إلا أثناء اتصاله بالإنترنت.",
                hi: "दूसरा डिवाइस अभी उपलब्ध नहीं है। उससे शेड्यूल केवल तभी माँगा जा सकता है जब वह ऑनलाइन हो।",
                bn: "অন্য ডিভাইসটি এখন উপলব্ধ নয়। এটি অনলাইনে থাকলেই কেবল সময়সূচি চাওয়া যায়।",
                ur: "دوسرا ڈیوائس اس وقت دستیاب نہیں ہے۔ اس سے شیڈول صرف اسی وقت مانگا جا سکتا ہے جب وہ آن لائن ہو۔",
                zh: "另一台设备当前不可用。只有在其在线时才能请求其计划。");

            Add("The other device does not take schedules from other devices. Turn this on in its settings.",
                ru: "Другое устройство не принимает расписания от других устройств. Включите это в его настройках.",
                uk: "Інший пристрій не приймає розклади від інших пристроїв. Увімкніть це в його налаштуваннях.",
                de: "Das andere Gerät nimmt keine Zeitpläne von anderen Geräten an. Schalten Sie dies in dessen Einstellungen ein.",
                it: "L'altro dispositivo non accetta pianificazioni da altri dispositivi. Attivalo nelle sue impostazioni.",
                es: "El otro dispositivo no acepta programaciones de otros dispositivos. Actívalo en su configuración.",
                fr: "L'autre appareil n'accepte pas de plannings d'autres appareils. Activez cette option dans ses paramètres.",
                pt: "O outro dispositivo não aceita agendamentos de outros dispositivos. Ative isso nas configurações dele.",
                ar: "الجهاز الآخر لا يقبل الجداول من الأجهزة الأخرى. فعّل ذلك في إعداداته.",
                hi: "दूसरा डिवाइस अन्य डिवाइसों से शेड्यूल स्वीकार नहीं करता। इसे उसकी सेटिंग्स में चालू करें।",
                bn: "অন্য ডিভাইসটি অন্যান্য ডিভাইস থেকে সময়সূচি গ্রহণ করে না। এর সেটিংসে এটি চালু করুন।",
                ur: "دوسرا ڈیوائس دوسرے ڈیوائسز سے شیڈولز قبول نہیں کرتا۔ اس کی ترتیبات میں اسے آن کریں۔",
                zh: "另一台设备不接受来自其他设备的计划。请在其设置中开启此项。");

            Add("The other device cannot do this: it takes no schedules from other devices, or it does not run this kind of schedule.",
                ru: "Другое устройство не может это сделать: оно не принимает расписания от других устройств или не выполняет такой вид расписания.",
                uk: "Інший пристрій не може цього зробити: він не приймає розклади від інших пристроїв або не виконує такого виду розкладу.",
                de: "Das andere Gerät kann das nicht: Es nimmt keine Zeitpläne von anderen Geräten an oder führt diese Art von Zeitplan nicht aus.",
                it: "L'altro dispositivo non può farlo: non accetta pianificazioni da altri dispositivi oppure non esegue questo tipo di pianificazione.",
                es: "El otro dispositivo no puede hacer esto: no acepta programaciones de otros dispositivos o no ejecuta este tipo de programación.",
                fr: "L'autre appareil ne peut pas faire cela : il n'accepte pas de plannings d'autres appareils ou n'exécute pas ce type de planning.",
                pt: "O outro dispositivo não pode fazer isso: ele não aceita agendamentos de outros dispositivos ou não executa esse tipo de agendamento.",
                ar: "لا يمكن للجهاز الآخر تنفيذ ذلك: فهو لا يقبل الجداول من الأجهزة الأخرى أو لا ينفّذ هذا النوع من الجداول.",
                hi: "दूसरा डिवाइस यह नहीं कर सकता: वह अन्य डिवाइसों से शेड्यूल स्वीकार नहीं करता या इस प्रकार का शेड्यूल नहीं चलाता।",
                bn: "অন্য ডিভাইসটি এটি করতে পারে না: এটি অন্য ডিভাইস থেকে সময়সূচি গ্রহণ করে না বা এই ধরনের সময়সূচি চালায় না।",
                ur: "دوسرا ڈیوائس یہ نہیں کر سکتا: یہ دوسرے ڈیوائسز سے شیڈولز قبول نہیں کرتا یا اس قسم کا شیڈول نہیں چلاتا۔",
                zh: "另一台设备无法执行此操作：它不接受来自其他设备的计划，或不支持此类计划。");

            Add("The other device did not accept this request.",
                ru: "Другое устройство не приняло этот запрос.",
                uk: "Інший пристрій не прийняв цей запит.",
                de: "Das andere Gerät hat diese Anfrage nicht angenommen.",
                it: "L'altro dispositivo non ha accettato questa richiesta.",
                es: "El otro dispositivo no aceptó esta solicitud.",
                fr: "L'autre appareil n'a pas accepté cette demande.",
                pt: "O outro dispositivo não aceitou este pedido.",
                ar: "لم يقبل الجهاز الآخر هذا الطلب.",
                hi: "दूसरे डिवाइस ने इस अनुरोध को स्वीकार नहीं किया।",
                bn: "অন্য ডিভাইসটি এই অনুরোধটি গ্রহণ করেনি।",
                ur: "دوسرے ڈیوائس نے اس درخواست کو قبول نہیں کیا۔",
                zh: "另一台设备未接受此请求。");

            Add("The other device could not use this schedule: a part of it is missing, out of range or not understood.",
                ru: "Другое устройство не смогло использовать это расписание: какая-то его часть отсутствует, выходит за допустимые пределы или не понята.",
                uk: "Інший пристрій не зміг використати цей розклад: якась його частина відсутня, виходить за допустимі межі або незрозуміла.",
                de: "Das andere Gerät konnte diesen Zeitplan nicht verwenden: Ein Teil fehlt, liegt außerhalb des gültigen Bereichs oder wird nicht verstanden.",
                it: "L'altro dispositivo non ha potuto usare questa pianificazione: una parte manca, è fuori intervallo o non è compresa.",
                es: "El otro dispositivo no pudo usar esta programación: falta una parte, está fuera de rango o no se entiende.",
                fr: "L'autre appareil n'a pas pu utiliser ce planning : une partie est manquante, hors plage ou incomprise.",
                pt: "O outro dispositivo não pôde usar este agendamento: uma parte está ausente, fora do intervalo ou não foi compreendida.",
                ar: "تعذّر على الجهاز الآخر استخدام هذا الجدول: جزء منه مفقود أو خارج النطاق أو غير مفهوم.",
                hi: "दूसरा डिवाइस इस शेड्यूल का उपयोग नहीं कर सका: इसका कोई भाग गुम है, सीमा से बाहर है या समझ में नहीं आया।",
                bn: "অন্য ডিভাইসটি এই সময়সূচি ব্যবহার করতে পারেনি: এর একটি অংশ অনুপস্থিত, সীমার বাইরে বা বোধগম্য নয়।",
                ur: "دوسرا ڈیوائس اس شیڈول کو استعمال نہیں کر سکا: اس کا کوئی حصہ غائب ہے، حد سے باہر ہے یا سمجھ نہیں آیا۔",
                zh: "另一台设备无法使用此计划：部分内容缺失、超出范围或无法识别。");

            Add("The other device does not have this schedule or this folder.",
                ru: "У другого устройства нет этого расписания или этой папки.",
                uk: "В іншого пристрою немає цього розкладу або цієї папки.",
                de: "Das andere Gerät hat diesen Zeitplan oder diesen Ordner nicht.",
                it: "L'altro dispositivo non ha questa pianificazione o questa cartella.",
                es: "El otro dispositivo no tiene esta programación ni esta carpeta.",
                fr: "L'autre appareil n'a pas ce planning ni ce dossier.",
                pt: "O outro dispositivo não tem este agendamento nem esta pasta.",
                ar: "لا يوجد هذا الجدول أو هذا المجلد على الجهاز الآخر.",
                hi: "दूसरे डिवाइस पर यह शेड्यूल या यह फ़ोल्डर नहीं है।",
                bn: "অন্য ডিভাইসে এই সময়সূচি বা এই ফোল্ডার নেই।",
                ur: "دوسرے ڈیوائس پر یہ شیڈول یا یہ فولڈر موجود نہیں ہے۔",
                zh: "另一台设备上没有此计划或此文件夹。");

            Add("A folder of this schedule is locked with a PIN that the other device does not keep. Open the folder on that device once and enter the PIN there.",
                ru: "Папка из этого расписания закрыта PIN-кодом, которого нет у другого устройства. Откройте папку на том устройстве один раз и введите PIN-код там.",
                uk: "Папка з цього розкладу закрита PIN-кодом, якого немає в іншого пристрою. Відкрийте папку на тому пристрої один раз і введіть PIN-код там.",
                de: "Ein Ordner dieses Zeitplans ist mit einer PIN gesperrt, die das andere Gerät nicht gespeichert hat. Öffnen Sie den Ordner einmal auf diesem Gerät und geben Sie dort die PIN ein.",
                it: "Una cartella di questa pianificazione è bloccata con un PIN che l'altro dispositivo non conserva. Apri la cartella su quel dispositivo una volta e inserisci lì il PIN.",
                es: "Una carpeta de esta programación está bloqueada con un PIN que el otro dispositivo no guarda. Abre la carpeta en ese dispositivo una vez e introduce allí el PIN.",
                fr: "Un dossier de ce planning est verrouillé par un code PIN que l'autre appareil ne conserve pas. Ouvrez le dossier une fois sur cet appareil et saisissez-y le PIN.",
                pt: "Uma pasta deste agendamento está bloqueada com um PIN que o outro dispositivo não guarda. Abra a pasta nesse dispositivo uma vez e digite o PIN lá.",
                ar: "أحد مجلدات هذا الجدول مقفل برمز PIN لا يحتفظ به الجهاز الآخر. افتح المجلد على ذلك الجهاز مرة واحدة وأدخل الرمز هناك.",
                hi: "इस शेड्यूल का एक फ़ोल्डर ऐसे PIN से लॉक है जो दूसरे डिवाइस के पास नहीं है। उस डिवाइस पर फ़ोल्डर एक बार खोलें और वहाँ PIN दर्ज करें।",
                bn: "এই সময়সূচির একটি ফোল্ডার এমন একটি PIN দিয়ে লক করা যা অন্য ডিভাইসে সংরক্ষিত নেই। সেই ডিভাইসে একবার ফোল্ডারটি খুলুন এবং সেখানে PIN দিন।",
                ur: "اس شیڈول کا ایک فولڈر ایسے PIN سے مقفل ہے جو دوسرے ڈیوائس کے پاس نہیں ہے۔ اس ڈیوائس پر ایک بار فولڈر کھولیں اور وہاں PIN درج کریں۔",
                zh: "此计划中的一个文件夹被另一台设备未保存的 PIN 锁定。请在该设备上打开该文件夹一次并输入 PIN。");

            Add("The other device did not answer in time. If it is waiting for a confirmation, confirm it on that device.",
                ru: "Другое устройство не ответило вовремя. Если оно ждёт подтверждения, подтвердите на том устройстве.",
                uk: "Інший пристрій не відповів вчасно. Якщо він чекає підтвердження, підтвердіть на тому пристрої.",
                de: "Das andere Gerät hat nicht rechtzeitig geantwortet. Wenn es auf eine Bestätigung wartet, bestätigen Sie sie auf diesem Gerät.",
                it: "L'altro dispositivo non ha risposto in tempo. Se è in attesa di conferma, conferma su quel dispositivo.",
                es: "El otro dispositivo no respondió a tiempo. Si está esperando una confirmación, confírmala en ese dispositivo.",
                fr: "L'autre appareil n'a pas répondu à temps. S'il attend une confirmation, confirmez sur cet appareil.",
                pt: "O outro dispositivo não respondeu a tempo. Se estiver aguardando confirmação, confirme nesse dispositivo.",
                ar: "لم يجب الجهاز الآخر في الوقت المناسب. إذا كان ينتظر تأكيدًا، فأكّده على ذلك الجهاز.",
                hi: "दूसरा डिवाइस समय पर जवाब नहीं दे पाया। यदि वह पुष्टि की प्रतीक्षा कर रहा है, तो उस डिवाइस पर पुष्टि करें।",
                bn: "অন্য ডিভাইসটি সময়মতো উত্তর দেয়নি। এটি নিশ্চিতকরণের অপেক্ষায় থাকলে সেই ডিভাইসে নিশ্চিত করুন।",
                ur: "دوسرے ڈیوائس نے وقت پر جواب نہیں دیا۔ اگر وہ تصدیق کا انتظار کر رہا ہے تو اس ڈیوائس پر تصدیق کریں۔",
                zh: "另一台设备未及时响应。如果它正在等待确认，请在该设备上确认。");

            Add("Scheduled file operations service mode is not part of the Store edition of CyrFlip.",
                ru: "Режим службы для файловых операций по расписанию не входит в Store-версию CyrFlip.", uk: "Режим служби для файлових операцій за розкладом не входить до Store-версії CyrFlip.", de: "Der Dienstmodus für geplante Dateivorgänge ist nicht Teil der Store-Edition von CyrFlip.", it: "La modalità servizio per le operazioni sui file pianificate non fa parte dell'edizione Store di CyrFlip.",
                es: "El modo de servicio de las operaciones de archivos programadas no forma parte de la edición Store de CyrFlip.", fr: "Le mode service des opérations de fichiers planifiées ne fait pas partie de l'édition Store de CyrFlip.", pt: "O modo de serviço das operações de arquivos agendadas não faz parte da edição Store do CyrFlip.", ar: "وضع الخدمة لعمليات الملفات المجدولة ليس جزءًا من إصدار Store من CyrFlip.",
                hi: "निर्धारित फ़ाइल कार्यों का सेवा मोड CyrFlip के Store संस्करण में शामिल नहीं है।", bn: "নির্ধারিত ফাইল অপারেশনের সার্ভিস মোড CyrFlip-এর Store সংস্করণে নেই।", ur: "شیڈول شدہ فائل آپریشنز کا سروس موڈ CyrFlip کے Store ایڈیشن میں شامل نہیں ہے۔", zh: "CyrFlip 的 Store 版本不包含计划文件操作的服务模式。");

            Add("Registration failed.",
                ru: "Не удалось зарегистрировать.", uk: "Не вдалося зареєструвати.", de: "Registrierung fehlgeschlagen.", it: "Registrazione non riuscita.",
                es: "Error al registrar.", fr: "Échec de l'enregistrement.", pt: "Falha no registro.", ar: "فشل التسجيل.",
                hi: "पंजीकरण विफल रहा।", bn: "নিবন্ধন ব্যর্থ হয়েছে।", ur: "رجسٹریشن ناکام ہو گئی۔", zh: "注册失败。");

            Add("Removal failed.",
                ru: "Не удалось удалить.", uk: "Не вдалося видалити.", de: "Entfernen fehlgeschlagen.", it: "Rimozione non riuscita.",
                es: "Error al quitar.", fr: "Échec de la suppression.", pt: "Falha na remoção.", ar: "فشلت الإزالة.",
                hi: "हटाना विफल रहा।", bn: "সরানো ব্যর্থ হয়েছে।", ur: "ہٹانا ناکام ہو گیا۔", zh: "删除失败。");

            Add("Unknown command.",
                ru: "Неизвестная команда.", uk: "Невідома команда.", de: "Unbekannter Befehl.", it: "Comando sconosciuto.",
                es: "Comando desconocido.", fr: "Commande inconnue.", pt: "Comando desconhecido.", ar: "أمر غير معروف.",
                hi: "अज्ञात कमांड।", bn: "অজানা কমান্ড।", ur: "نامعلوم کمانڈ۔", zh: "未知命令。");

            Add("Opened.",
                ru: "Открыто.", uk: "Відкрито.", de: "Geöffnet.", it: "Aperto.",
                es: "Abierto.", fr: "Ouvert.", pt: "Aberto.", ar: "تم الفتح.",
                hi: "खोला गया।", bn: "খোলা হয়েছে।", ur: "کھول دیا گیا۔", zh: "已打开。");

            Add("Run my list when I am not signed in",
                ru: "Выполнять мой список, когда я не вошёл в систему", uk: "Виконувати мій список, коли я не в системі", de: "Meine Liste ausführen, wenn ich nicht angemeldet bin", it: "Esegui il mio elenco quando non ho effettuato l'accesso",
                es: "Ejecutar mi lista cuando no haya iniciado sesión", fr: "Exécuter ma liste quand je ne suis pas connecté", pt: "Executar minha lista quando eu não estiver conectado", ar: "شغّل قائمتي عندما لا أكون مسجل الدخول",
                hi: "मेरे साइन इन न होने पर भी मेरी सूची चलाएँ", bn: "আমি সাইন ইন না থাকলেও আমার তালিকা চালান", ur: "جب میں سائن ان نہ ہوں تب بھی میری فہرست چلائیں", zh: "未登录时也运行我的列表");

            Add("Registers a Windows service under your account so scheduled operations run even when you are signed out.",
                ru: "Регистрирует службу Windows под вашей учётной записью, чтобы операции по расписанию выполнялись и после выхода из системы.", uk: "Реєструє службу Windows під вашим обліковим записом, щоб операції за розкладом виконувалися й після виходу із системи.", de: "Registriert einen Windows-Dienst unter Ihrem Konto, damit geplante Vorgänge auch nach der Abmeldung laufen.", it: "Registra un servizio Windows con il tuo account, così le operazioni pianificate vengono eseguite anche dopo la disconnessione.",
                es: "Registra un servicio de Windows con tu cuenta para que las operaciones programadas se ejecuten aunque hayas cerrado sesión.", fr: "Enregistre un service Windows sous votre compte pour que les opérations planifiées s'exécutent même après la déconnexion.", pt: "Registra um serviço do Windows na sua conta para que as operações agendadas sejam executadas mesmo após você sair.", ar: "يسجّل خدمة Windows ضمن حسابك لتعمل العمليات المجدولة حتى بعد تسجيل خروجك.",
                hi: "आपके खाते के अंतर्गत एक Windows सेवा पंजीकृत करता है, ताकि साइन आउट होने पर भी निर्धारित कार्य चलें।", bn: "আপনার অ্যাকাউন্টের অধীনে একটি Windows সার্ভিস নিবন্ধন করে, যাতে সাইন আউট থাকলেও নির্ধারিত অপারেশন চলে।", ur: "آپ کے اکاؤنٹ کے تحت ایک Windows سروس رجسٹر کرتا ہے تاکہ سائن آؤٹ ہونے پر بھی شیڈول شدہ آپریشنز چلیں۔", zh: "在您的账户下注册一个 Windows 服务，使您注销后计划操作仍能运行。");

            Add("Windows asks for your account password; a PIN does not work.",
                ru: "Windows спрашивает пароль учётной записи, PIN-код не подойдёт.", uk: "Windows запитує пароль облікового запису, PIN-код не підійде.", de: "Windows fragt nach dem Kennwort Ihres Kontos, eine PIN funktioniert nicht.", it: "Windows chiede la password dell'account, il PIN non va bene.",
                es: "Windows pide la contraseña de tu cuenta; un PIN no sirve.", fr: "Windows demande le mot de passe de votre compte ; un code PIN ne convient pas.", pt: "O Windows pede a senha da sua conta; um PIN não funciona.", ar: "يطلب Windows كلمة مرور حسابك، ولا يصلح رمز PIN.",
                hi: "Windows आपके खाते का पासवर्ड माँगता है, PIN काम नहीं करता।", bn: "Windows আপনার অ্যাকাউন্টের পাসওয়ার্ড চায়, PIN চলবে না।", ur: "Windows آپ کے اکاؤنٹ کا پاس ورڈ مانگتا ہے، PIN کام نہیں کرتا۔", zh: "Windows 要求输入账户密码，不能使用 PIN。");

            Add("Update service password",
                ru: "Обновить пароль службы", uk: "Оновити пароль служби", de: "Dienst-Kennwort aktualisieren", it: "Aggiorna la password del servizio",
                es: "Actualizar la contraseña del servicio", fr: "Mettre à jour le mot de passe du service", pt: "Atualizar a senha do serviço", ar: "تحديث كلمة مرور الخدمة",
                hi: "सेवा का पासवर्ड अपडेट करें", bn: "সার্ভিসের পাসওয়ার্ড আপডেট করুন", ur: "سروس کا پاس ورڈ اپ ڈیٹ کریں", zh: "更新服务密码");

            Add("Remove service",
                ru: "Удалить службу", uk: "Видалити службу", de: "Dienst entfernen", it: "Rimuovi il servizio",
                es: "Quitar el servicio", fr: "Supprimer le service", pt: "Remover o serviço", ar: "إزالة الخدمة",
                hi: "सेवा हटाएँ", bn: "সার্ভিস সরান", ur: "سروس ہٹائیں", zh: "删除服务");

            Add("The service needs your new Windows password.",
                ru: "Службе нужен ваш новый пароль Windows.", uk: "Службі потрібен ваш новий пароль Windows.", de: "Der Dienst braucht Ihr neues Windows-Kennwort.", it: "Il servizio ha bisogno della tua nuova password di Windows.",
                es: "El servicio necesita tu nueva contraseña de Windows.", fr: "Le service a besoin de votre nouveau mot de passe Windows.", pt: "O serviço precisa da sua nova senha do Windows.", ar: "تحتاج الخدمة إلى كلمة مرور Windows الجديدة الخاصة بك.",
                hi: "सेवा को आपका नया Windows पासवर्ड चाहिए।", bn: "সার্ভিসের জন্য আপনার নতুন Windows পাসওয়ার্ড দরকার।", ur: "سروس کو آپ کا نیا Windows پاس ورڈ درکار ہے۔", zh: "服务需要您新的 Windows 密码。");

            Add("Waiting for Windows..",
                ru: "Ожидание Windows..", uk: "Очікування Windows..", de: "Warten auf Windows..", it: "In attesa di Windows..",
                es: "Esperando a Windows..", fr: "En attente de Windows..", pt: "Aguardando o Windows..", ar: "في انتظار Windows..",
                hi: "Windows की प्रतीक्षा..", bn: "Windows-এর জন্য অপেক্ষা..", ur: "Windows کا انتظار..", zh: "正在等待 Windows..");

            Add("Administrator approval was cancelled.",
                ru: "Разрешение администратора отменено.", uk: "Дозвіл адміністратора скасовано.", de: "Die Administratorfreigabe wurde abgebrochen.", it: "L'approvazione dell'amministratore è stata annullata.",
                es: "Se canceló la aprobación de administrador.", fr: "L'autorisation d'administrateur a été annulée.", pt: "A aprovação de administrador foi cancelada.", ar: "أُلغيت موافقة المسؤول.",
                hi: "व्यवस्थापक की अनुमति रद्द कर दी गई।", bn: "প্রশাসকের অনুমোদন বাতিল করা হয়েছে।", ur: "منتظم کی منظوری منسوخ کر دی گئی۔", zh: "已取消管理员授权。");

            Add("Windows did not accept the password. Use the account password, not the PIN.",
                ru: "Windows не приняла пароль. Введите пароль учётной записи, а не PIN-код.", uk: "Windows не прийняла пароль. Введіть пароль облікового запису, а не PIN-код.", de: "Windows hat das Kennwort nicht angenommen. Verwenden Sie das Kontokennwort, nicht die PIN.", it: "Windows non ha accettato la password. Usa la password dell'account, non il PIN.",
                es: "Windows no aceptó la contraseña. Usa la contraseña de la cuenta, no el PIN.", fr: "Windows a refusé le mot de passe. Utilisez le mot de passe du compte, pas le code PIN.", pt: "O Windows não aceitou a senha. Use a senha da conta, não o PIN.", ar: "لم يقبل Windows كلمة المرور. استخدم كلمة مرور الحساب وليس رمز PIN.",
                hi: "Windows ने पासवर्ड स्वीकार नहीं किया। PIN नहीं, खाते का पासवर्ड डालें।", bn: "Windows পাসওয়ার্ড গ্রহণ করেনি। PIN নয়, অ্যাকাউন্টের পাসওয়ার্ড দিন।", ur: "Windows نے پاس ورڈ قبول نہیں کیا۔ PIN نہیں، اکاؤنٹ کا پاس ورڈ استعمال کریں۔", zh: "Windows 未接受该密码。请使用账户密码，而不是 PIN。");

            Add("A service for your account already exists. Remove it and try again.",
                ru: "Служба для вашей учётной записи уже есть. Удалите её и повторите.", uk: "Служба для вашого облікового запису вже є. Видаліть її та повторіть.", de: "Für Ihr Konto gibt es bereits einen Dienst. Entfernen Sie ihn und versuchen Sie es erneut.", it: "Esiste già un servizio per il tuo account. Rimuovilo e riprova.",
                es: "Ya existe un servicio para tu cuenta. Quítalo e inténtalo de nuevo.", fr: "Un service existe déjà pour votre compte. Supprimez-le et réessayez.", pt: "Já existe um serviço para a sua conta. Remova-o e tente novamente.", ar: "توجد خدمة لحسابك بالفعل. أزلها وأعد المحاولة.",
                hi: "आपके खाते के लिए सेवा पहले से मौजूद है। उसे हटाकर फिर कोशिश करें।", bn: "আপনার অ্যাকাউন্টের জন্য একটি সার্ভিস আগেই আছে। সেটি সরিয়ে আবার চেষ্টা করুন।", ur: "آپ کے اکاؤنٹ کے لیے سروس پہلے سے موجود ہے۔ اسے ہٹا کر دوبارہ کوشش کریں۔", zh: "您的账户已有一个服务。请删除后重试。");

            Add("The service mode is not available on this computer or for this account.",
                ru: "Режим службы недоступен на этом компьютере или для этой учётной записи.", uk: "Режим служби недоступний на цьому комп'ютері або для цього облікового запису.", de: "Der Dienstmodus ist auf diesem Computer oder für dieses Konto nicht verfügbar.", it: "La modalità servizio non è disponibile su questo computer o per questo account.",
                es: "El modo de servicio no está disponible en este equipo o para esta cuenta.", fr: "Le mode service n'est pas disponible sur cet ordinateur ou pour ce compte.", pt: "O modo de serviço não está disponível neste computador ou para esta conta.", ar: "وضع الخدمة غير متاح على هذا الكمبيوتر أو لهذا الحساب.",
                hi: "इस कंप्यूटर पर या इस खाते के लिए सेवा मोड उपलब्ध नहीं है।", bn: "এই কম্পিউটারে বা এই অ্যাকাউন্টের জন্য সার্ভিস মোড উপলব্ধ নয়।", ur: "اس کمپیوٹر پر یا اس اکاؤنٹ کے لیے سروس موڈ دستیاب نہیں ہے۔", zh: "此计算机或此账户无法使用服务模式。");

            Add("The service could not be changed (Windows error {0}). Details are in scheduled.log.",
                ru: "Не удалось изменить службу (ошибка Windows {0}). Подробности в scheduled.log.", uk: "Не вдалося змінити службу (помилка Windows {0}). Подробиці в scheduled.log.", de: "Der Dienst konnte nicht geändert werden (Windows-Fehler {0}). Details stehen in scheduled.log.", it: "Impossibile modificare il servizio (errore di Windows {0}). I dettagli sono in scheduled.log.",
                es: "No se pudo cambiar el servicio (error de Windows {0}). Los detalles están en scheduled.log.", fr: "Impossible de modifier le service (erreur Windows {0}). Les détails sont dans scheduled.log.", pt: "Não foi possível alterar o serviço (erro do Windows {0}). Os detalhes estão em scheduled.log.", ar: "تعذّر تغيير الخدمة (خطأ Windows ‏{0}). التفاصيل في scheduled.log.",
                hi: "सेवा बदली नहीं जा सकी (Windows त्रुटि {0})। विवरण scheduled.log में है।", bn: "সার্ভিস পরিবর্তন করা যায়নি (Windows ত্রুটি {0})। বিস্তারিত scheduled.log-এ আছে।", ur: "سروس تبدیل نہیں ہو سکی (Windows خرابی {0})۔ تفصیل scheduled.log میں ہے۔", zh: "无法更改服务（Windows 错误 {0}）。详情见 scheduled.log。");

            Add("The service runs the list with the full rights of your account.",
                ru: "Служба выполняет список с полными правами вашей учётной записи.",
                uk: "Служба виконує список з повними правами вашого облікового запису.",
                de: "Der Dienst führt die Liste mit den vollen Rechten Ihres Kontos aus.",
                it: "Il servizio esegue l'elenco con tutti i diritti del tuo account.",
                es: "El servicio ejecuta la lista con todos los derechos de tu cuenta.",
                fr: "Le service exécute la liste avec tous les droits de votre compte.",
                pt: "O serviço executa a lista com todos os direitos da sua conta.",
                ar: "تنفّذ الخدمة القائمة بكامل حقوق حسابك.",
                hi: "सेवा आपके खाते के पूरे अधिकारों से सूची चलाती है।",
                bn: "পরিষেবাটি আপনার অ্যাকাউন্টের পূর্ণ অধিকার নিয়ে তালিকা চালায়।",
                ur: "سروس آپ کے اکاؤنٹ کے مکمل حقوق کے ساتھ فہرست چلاتی ہے۔",
                zh: "该服务以您账户的全部权限运行列表。");
            Add("For an administrator account this means: any program that can change the list or the service files gains administrator rights.",
                ru: "Для учётной записи администратора это значит: любая программа, которая может изменить список или файлы службы, получает права администратора.",
                uk: "Для облікового запису адміністратора це означає: будь-яка програма, яка може змінити список або файли служби, отримує права адміністратора.",
                de: "Bei einem Administratorkonto bedeutet das: Jedes Programm, das die Liste oder die Dienstdateien ändern kann, erhält Administratorrechte.",
                it: "Per un account amministratore significa che qualsiasi programma in grado di modificare l'elenco o i file del servizio ottiene i diritti di amministratore.",
                es: "Para una cuenta de administrador esto significa que cualquier programa que pueda cambiar la lista o los archivos del servicio obtiene derechos de administrador.",
                fr: "Pour un compte administrateur, cela signifie que tout programme capable de modifier la liste ou les fichiers du service obtient les droits d'administrateur.",
                pt: "Para uma conta de administrador, isso significa que qualquer programa capaz de alterar a lista ou os arquivos do serviço obtém direitos de administrador.",
                ar: "وبالنسبة إلى حساب المسؤول يعني هذا: أي برنامج يستطيع تغيير القائمة أو ملفات الخدمة يحصل على حقوق المسؤول.",
                hi: "व्यवस्थापक खाते के लिए इसका अर्थ है: जो भी प्रोग्राम सूची या सेवा की फ़ाइलें बदल सकता है, उसे व्यवस्थापक अधिकार मिल जाते हैं।",
                bn: "প্রশাসক অ্যাকাউন্টের ক্ষেত্রে এর অর্থ: যে প্রোগ্রাম তালিকা বা পরিষেবার ফাইল বদলাতে পারে, সে প্রশাসকের অধিকার পায়।",
                ur: "منتظم اکاؤنٹ کے لیے اس کا مطلب ہے: جو بھی پروگرام فہرست یا سروس کی فائلیں بدل سکتا ہے اسے منتظم کے حقوق مل جاتے ہیں۔",
                zh: "对于管理员账户，这意味着：任何能够修改列表或服务文件的程序都会获得管理员权限。");
            Add("The rights are set when the service starts, so they also appear after a standard account is promoted.",
                ru: "Права определяются при запуске службы, поэтому они появятся и после повышения обычной учётной записи.",
                uk: "Права визначаються під час запуску служби, тому вони з'являться і після підвищення звичайного облікового запису.",
                de: "Die Rechte werden beim Start des Dienstes festgelegt, sie gelten also auch, nachdem ein Standardkonto hochgestuft wurde.",
                it: "I diritti vengono stabiliti all'avvio del servizio, quindi compaiono anche dopo la promozione di un account standard.",
                es: "Los derechos se fijan al iniciar el servicio, así que también aparecen después de ascender una cuenta estándar.",
                fr: "Les droits sont fixés au démarrage du service : ils apparaissent donc aussi après la promotion d'un compte standard.",
                pt: "Os direitos são definidos quando o serviço inicia, portanto também aparecem depois que uma conta padrão é promovida.",
                ar: "تُحدَّد الحقوق عند بدء الخدمة، لذلك تظهر أيضاً بعد ترقية حساب عادي.",
                hi: "अधिकार सेवा शुरू होने पर तय होते हैं, इसलिए सामान्य खाते को पदोन्नत करने के बाद भी वे मिल जाते हैं।",
                bn: "পরিষেবা চালু হওয়ার সময় অধিকার ঠিক হয়, তাই সাধারণ অ্যাকাউন্ট উন্নীত করার পরেও সেগুলো পাওয়া যায়।",
                ur: "حقوق سروس شروع ہوتے وقت طے ہوتے ہیں، اس لیے عام اکاؤنٹ کو ترقی دینے کے بعد بھی مل جاتے ہیں۔",
                zh: "权限在服务启动时确定，因此标准账户被提升后同样会获得这些权限。");
            Add("Windows will ask for permission and for your password.",
                ru: "Windows спросит разрешение и ваш пароль.",
                uk: "Windows запитає дозвіл і ваш пароль.",
                de: "Windows fragt nach der Erlaubnis und nach Ihrem Kennwort.",
                it: "Windows chiederà l'autorizzazione e la password.",
                es: "Windows pedirá permiso y tu contraseña.",
                fr: "Windows demandera votre autorisation et votre mot de passe.",
                pt: "O Windows pedirá permissão e a sua senha.",
                ar: "سيطلب Windows الإذن وكلمة مرورك.",
                hi: "Windows अनुमति और आपका पासवर्ड माँगेगा।",
                bn: "Windows অনুমতি ও আপনার পাসওয়ার্ড চাইবে।",
                ur: "Windows اجازت اور آپ کا پاس ورڈ مانگے گا۔",
                zh: "Windows 将请求许可并要求输入您的密码。");

            Add("Sign in to this account again to accept scheduled operations from other devices.",
                ru: "Войдите в этот аккаунт ещё раз, чтобы принимать операции по расписанию с других устройств.",
                uk: "Увійдіть у цей акаунт ще раз, щоб приймати операції за розкладом з інших пристроїв.",
                de: "Melden Sie sich erneut bei diesem Konto an, um geplante Vorgänge von anderen Geräten anzunehmen.",
                it: "Accedi di nuovo a questo account per accettare operazioni pianificate da altri dispositivi.",
                es: "Inicia sesión de nuevo en esta cuenta para aceptar operaciones programadas desde otros dispositivos.",
                fr: "Reconnectez-vous à ce compte pour accepter les opérations planifiées d'autres appareils.",
                pt: "Entre novamente nesta conta para aceitar operações agendadas de outros dispositivos.",
                ar: "سجّل الدخول إلى هذا الحساب مجدداً لقبول العمليات المجدولة من الأجهزة الأخرى.",
                hi: "अन्य डिवाइस से निर्धारित कार्य स्वीकार करने के लिए इस खाते में फिर से साइन इन करें।",
                bn: "অন্যান্য ডিভাইস থেকে নির্ধারিত কাজ গ্রহণ করতে এই অ্যাকাউন্টে আবার সাইন ইন করুন।",
                ur: "دوسرے آلات سے شیڈول شدہ کارروائیاں قبول کرنے کے لیے اس اکاؤنٹ میں دوبارہ سائن ان کریں۔",
                zh: "请重新登录此账户，以接受来自其他设备的计划操作。");

            Add("Sign in to this account again to stop accepting scheduled operations from other devices.",
                ru: "Войдите в этот аккаунт ещё раз, чтобы перестать принимать операции по расписанию с других устройств.",
                uk: "Увійдіть у цей акаунт ще раз, щоб перестати приймати операції за розкладом з інших пристроїв.",
                de: "Melden Sie sich erneut bei diesem Konto an, um keine geplanten Vorgänge von anderen Geräten mehr anzunehmen.",
                it: "Accedi di nuovo a questo account per smettere di accettare operazioni pianificate da altri dispositivi.",
                es: "Inicia sesión de nuevo en esta cuenta para dejar de aceptar operaciones programadas desde otros dispositivos.",
                fr: "Reconnectez-vous à ce compte pour ne plus accepter les opérations planifiées d'autres appareils.",
                pt: "Entre novamente nesta conta para parar de aceitar operações agendadas de outros dispositivos.",
                ar: "سجّل الدخول إلى هذا الحساب مجدداً لإيقاف قبول العمليات المجدولة من الأجهزة الأخرى.",
                hi: "अन्य डिवाइस से निर्धारित कार्य स्वीकार करना बंद करने के लिए इस खाते में फिर से साइन इन करें।",
                bn: "অন্যান্য ডিভাইস থেকে নির্ধারিত কাজ গ্রহণ করা বন্ধ করতে এই অ্যাকাউন্টে আবার সাইন ইন করুন।",
                ur: "دوسرے آلات سے شیڈول شدہ کارروائیاں قبول کرنا بند کرنے کے لیے اس اکاؤنٹ میں دوبارہ سائن ان کریں۔",
                zh: "请重新登录此账户，以停止接受来自其他设备的计划操作。");

            AddScheduledHelpStrings();
        }
    }
}
