namespace CyrFlip
{
    /// <summary>
    /// The 13-language sentences of <c>window audit-layout</c> (ticket CYRFLP-0231). The window options, the unreadable
    /// window and the <c>--out</c> answers stay in the files that already own them.
    /// </summary>
    internal static partial class Localization
    {
        private static void AddAppCommandsWindowAuditStrings()
        {
            Add("The option --checks takes clipped, overlap, names, keyboard, contrast or all.",
                ru: "Параметр --checks принимает clipped, overlap, names, keyboard, contrast или all.",
                uk: "Параметр --checks приймає clipped, overlap, names, keyboard, contrast або all.",
                de: "Die Option --checks erwartet clipped, overlap, names, keyboard, contrast oder all.",
                it: "L'opzione --checks accetta clipped, overlap, names, keyboard, contrast o all.",
                es: "La opción --checks admite clipped, overlap, names, keyboard, contrast o all.",
                fr: "L'option --checks accepte clipped, overlap, names, keyboard, contrast ou all.",
                pt: "A opção --checks aceita clipped, overlap, names, keyboard, contrast ou all.",
                ar: "يقبل الخيار ‎--checks القيم clipped أو overlap أو names أو keyboard أو contrast أو all.",
                hi: "विकल्प --checks में clipped, overlap, names, keyboard, contrast या all दें।",
                bn: "--checks বিকল্পে clipped, overlap, names, keyboard, contrast বা all দিন।",
                ur: "‎--checks آپشن clipped، overlap، names، keyboard، contrast یا all قبول کرتا ہے۔",
                zh: "--checks 选项可取 clipped、overlap、names、keyboard、contrast 或 all。");
            Add("The option --skip takes rule names: {0}.",
                ru: "Параметр --skip принимает имена правил: {0}.",
                uk: "Параметр --skip приймає назви правил: {0}.",
                de: "Die Option --skip erwartet Regelnamen: {0}.",
                it: "L'opzione --skip accetta nomi di regole: {0}.",
                es: "La opción --skip admite nombres de reglas: {0}.",
                fr: "L'option --skip accepte des noms de règles : {0}.",
                pt: "A opção --skip aceita nomes de regras: {0}.",
                ar: "يقبل الخيار ‎--skip أسماء القواعد: {0}.",
                hi: "विकल्प --skip में नियमों के नाम दें: {0}।",
                bn: "--skip বিকল্পে নিয়মের নাম দিন: {0}।",
                ur: "‎--skip آپشن قواعد کے نام قبول کرتا ہے: {0}۔",
                zh: "--skip 选项需填写规则名称：{0}。");
            Add("No layout faults found in the window.",
                ru: "Дефектов разметки в окне не найдено.",
                uk: "Дефектів розмітки у вікні не знайдено.",
                de: "Im Fenster wurden keine Layoutfehler gefunden.",
                it: "Nessun difetto di layout trovato nella finestra.",
                es: "No se encontraron fallos de diseño en la ventana.",
                fr: "Aucun défaut de mise en page trouvé dans la fenêtre.",
                pt: "Nenhum defeito de layout encontrado na janela.",
                ar: "لم يتم العثور على عيوب في تخطيط النافذة.",
                hi: "विंडो के लेआउट में कोई खामी नहीं मिली।",
                bn: "উইন্ডোর বিন্যাসে কোনো ত্রুটি পাওয়া যায়নি।",
                ur: "ونڈو کے لے آؤٹ میں کوئی خامی نہیں ملی۔",
                zh: "未在窗口中发现布局问题。");
            Add("Found {0} layout faults in the window.",
                ru: "Найдено дефектов разметки в окне: {0}.",
                uk: "Знайдено дефектів розмітки у вікні: {0}.",
                de: "Im Fenster wurden {0} Layoutfehler gefunden.",
                it: "Difetti di layout trovati nella finestra: {0}.",
                es: "Fallos de diseño encontrados en la ventana: {0}.",
                fr: "Défauts de mise en page trouvés dans la fenêtre : {0}.",
                pt: "Defeitos de layout encontrados na janela: {0}.",
                ar: "عدد عيوب التخطيط التي عُثر عليها في النافذة: {0}.",
                hi: "विंडो में {0} लेआउट खामियाँ मिलीं।",
                bn: "উইন্ডোতে {0}টি বিন্যাস ত্রুটি পাওয়া গেছে।",
                ur: "ونڈو میں لے آؤٹ کی {0} خامیاں ملیں۔",
                zh: "在窗口中发现 {0} 个布局问题。");
            Add("Found {0} layout faults; listed {1} (the answer limit was reached).",
                ru: "Найдено дефектов разметки: {0}, перечислено: {1} (достигнут предел ответа).",
                uk: "Знайдено дефектів розмітки: {0}, перелічено: {1} (досягнуто межу відповіді).",
                de: "{0} Layoutfehler gefunden, {1} aufgelistet (das Antwortlimit wurde erreicht).",
                it: "Trovati {0} difetti di layout, elencati {1} (raggiunto il limite della risposta).",
                es: "Se encontraron {0} fallos de diseño y se listaron {1} (se alcanzó el límite de la respuesta).",
                fr: "{0} défauts de mise en page trouvés, {1} listés (la limite de réponse est atteinte).",
                pt: "{0} defeitos de layout encontrados, {1} listados (o limite da resposta foi atingido).",
                ar: "عُثر على {0} من عيوب التخطيط، وسُرد منها {1} (تم بلوغ حد الرد).",
                hi: "{0} लेआउट खामियाँ मिलीं, {1} सूचीबद्ध की गईं (उत्तर की सीमा पूरी हो गई)।",
                bn: "{0}টি বিন্যাস ত্রুটি পাওয়া গেছে, {1}টি তালিকাভুক্ত (উত্তরের সীমা পূর্ণ হয়েছে)।",
                ur: "لے آؤٹ کی {0} خامیاں ملیں، {1} درج کی گئیں (جواب کی حد پوری ہو گئی)۔",
                zh: "发现 {0} 个布局问题，列出 {1} 个（已达回复上限）。");
        }
    }
}
