# Сборка и Релиз - два понятия проекта

Чтобы тестовая итерация не стоила денег, а публикация ничего не забывала, в проекте есть
два чётко разделённых процесса.

| | **СБОРКА** (build) | **РЕЛИЗ** (release) |
| --- | --- | --- |
| Что это | Собрать exe, протестировать локально, при успехе - закоммитить | Документация/сайт + сборка на GitHub + winget + Microsoft Store + расширение VS Code |
| Где выполняется | **Локально** на машине разработчика | GitHub Actions (платно) + внешние площадки |
| Сколько стоит | **0 минут GitHub** | Платные минуты GitHub + ручные публикации |
| Чем запускается | `build.ps1` | `release.ps1` (+ ручные шаги по чек-листу) |
| Как часто | Постоянно, на каждую правку | Редко, осознанно |

Главное правило: **частая работа = сборка (бесплатно), редкая публикация = релиз (платно).**

---

## СБОРКА - `build.ps1`

Полностью локальная: build Release → тесты → стейджинг single-exe → деплой в синк-папки.
GitHub-минуты **не тратятся**.

```powershell
.\build.ps1                                   # собрать + протестировать + разложить локально
.\build.ps1 -Commit -Message "fix caret"      # то же + git commit (с маркером [skip ci])
.\build.ps1 -Commit -Message "fix caret" -Push # ещё и push в main
```

Каждая успешная сборка последним шагом записывается в **учёт релизов** `dev/releases/`
(контракт `RELEASE-LEDGER`, скрипт `scripts\release-ledger.ps1`): последняя собранная версия каждого
пакета, включая тестовые сборки. Запись учёта никогда не валит сборку - сбой это одна жёлтая строка.

Почему пуш сборки не платный: коммит получает `[skip ci]` в сообщении, и GitHub **нативно
пропускает** все воркфлоу для такого коммита. То есть «тестовая сборка», закоммиченная в main,
проходит бесплатно - мы её уже проверили локально.

> Если коммитишь вручную (не через `build.ps1`) и не хочешь платной CI-сборки - добавь
> `[skip ci]` в текст коммита сам.

---

## РЕЛИЗ - `release.ps1` + чек-лист

Релиз - единственное место, где осознанно тратятся платные минуты GitHub (подпись + упаковка
в `release.yml`) и делаются внешние публикации.

```powershell
.\release.ps1            # PREFLIGHT: проверки + локальный build/test + печать чек-листа. Без изменений в git.
.\release.ps1 -Offline   # PREFLIGHT без сетевых проверок (если origin недоступен)
.\release.ps1 -SkipStoreChannel   # PREFLIGHT без чтения состояния Store (шаг Store остаётся ручным)
.\release.ps1 -Push      # после зелёного preflight: создать тег vX и запустить сборку на GitHub
```

### Коды возврата preflight (`CHECK-VERDICT`)
- `0`: PASS - все проверки пройдены, локальный билд и тесты зелёные, чек-лист распечатан.
- `1`: FAIL - дефект (упали тесты, не сошлись зеркала описания в Store или CSV).
- `2`: NOT VERIFIED - проверка не смогла завершиться (отсутствует `dotnet`, недоступен `origin` без флага `-Offline`, etc.).
- Последней строкой в stdout всегда выводится строка вердикта: `release-preflight <ver>: PASS|FAIL (n)|NOT VERIFIED (n)`.


### Что делает `-Push`
1. Создаёт **пустой коммит** `release: vX.Y.Z` (якорь без `[skip ci]`).
2. Ставит тег `vX.Y.Z` и пушит ветку + тег.
3. Тег запускает `release.yml` → подписанный ZIP + `.sha256` + GitHub Release.
4. Записывает в учёт релизов (`dev/releases/builds.json`, kind `release`) и событие канала
   GitHub `submitted` - остальные шаги каналов записывает чек-лист (см. `scripts\release-ledger.ps1`).

### Защита от двойной оплаты
- `ci.yml` запускается только вручную (Actions -> CI -> Run workflow, S0081): ни пуш в `main`, ни
  pull request, ни тег его не запускают. Платит только `release.yml` по тегу.
- Между релизами работают только проверки до 5 секунд (`.\build.ps1 -Fast`); полная сборка и весь набор
  тестов - в preflight (`release.ps1`, он же собирает IconGen) и в `release.yml`.

### Полный чек-лист релиза (его же печатает `release.ps1`)
1. **GitHub-сборка зелёная** - `release.yml` собрал `CyrFlip-<ver>-windows-x64.zip` + `.sha256`
   и создал GitHub Release. Скопировать URL ZIP-ассета и SHA256 из лога.
2. **Сайт/доки** - деплоятся из `site/` через `.github/workflows/pages.yml` на пуше выше. Проверить GitHub Pages;
   обновить версии/чейнджлог в `site/`, если менялось поведение для пользователя.
3. **winget** (`SerZhyAle.CyrFlip`) - **не** `wingetcreate update`: та команда пересобирает манифест из
   уже опубликованного в winget-pkgs и меняет только версию с URL, так что `Description`,
   `ShortDescription`, `Tags` и `ReleaseNotes` этого репозитория до магазина не доезжают. Собирать из
   шаблонов `publishing/winget/*.yaml`: скопировать их в отдельную папку, подставить `__VERSION__` / `__URL__` /
   `__SHA256__`, нацелить `ReleaseNotesUrl` на `/releases/tag/v<ver>`, затем `winget validate` +
   `winget install --manifest <dir>` и `wingetcreate submit --prtitle "SerZhyAle.CyrFlip version <ver>"`.
   **Тело PR заполнить руками** (`gh pr edit`): `wingetcreate` отправляет шаблон Microsoft нетронутым,
   с пустым описанием и снятыми галочками, и такой PR читается как «ничего не проверено».
4. **Microsoft Store (MSIX)** - `publishing\msix\build-msix.ps1 -ReleaseZip <ZIP релиза> -Version <версия>` (identity
   Store скрипт читает из `publishing\msix\identity.json` и без него не собирает; Store ID `9NB4W41NGQJ4`),
   затем Partner Center → Create new submission → заменить `.msix` → *Store listings → Import* из
   `publishing/msix/store-listing-export.csv` (источник истины, все 13 языков; `publishing/msix/store-listings.md` и
   `publishing/store/listing-*.txt` **генерируются** из него скриптом `publishing/msix/render-listing-mirrors.ps1` и годятся
   только как ручной фолбэк) → Submit. Канал `msstore` здесь только на чтение: preflight `release.ps1` до
   тега читает живое состояние общим скриптом канона (один `msstore submission get`; код 1 останавливает
   релиз с причиной - например, висит черновик, сделанный в консоли; код 2 печатает, что шаг Store
   ручной, и ничего не меняет; одна строка-свидетельство на запуск в `dist\store-channel-evidence.jsonl`;
   `-SkipStoreChannel` пропускает проверку), загрузку и отправку делает человек в Partner Center.
   Детали: [publishing/msix/README.md](publishing/msix/README.md), [STORE_PUBLISHING.md](STORE_PUBLISHING.md).
5. **Расширение VS Code** (только если менялся `vscode-extension/`) - поднять `version` в
   `vscode-extension/package.json`, затем `npm install ; npm run compile ; npx @vscode/vsce publish`.
6. **Smoke-тест** опубликованного: `winget install` / установка из Store после прохождения сертификации.

> Шаги 3-5 требуют внешних кредов/интерактива и оставлены ручными намеренно - `release.ps1`
> их не выполняет, но печатает как чек-лист, чтобы ничего не забыть.

### Учёт релизов - `dev/releases/` (`RELEASE-LEDGER`)

Какая версия где опубликована, больше не спрашивается у площадок или у автора - это читается из
`dev/releases/`: `channels.json` (пакеты и каналы), `builds.json` (последняя сборка каждого пакета:
локальные сборки - `test`, релизный ZIP - `release`, MSIX - `release`/`msix`), `history.jsonl`
(все события публикации, append-only) и `RELEASES.md` (человекочитаемый рендер, руками не правится).
Пакета два - `cyrflip` (ZIP, winget, Store, одна версия `YY.M.D.HHmm`) и `cyrflip-vscode`
(Marketplace, своя версия). Один писатель - `scripts\release-ledger.ps1`; каждая строка чек-листа
выше несёт свою команду записи. Посмотреть:

```powershell
pwsh scripts\release-ledger.ps1 show      # что собрано, что live, что в полёте, по всем каналам
pwsh scripts\release-ledger.ps1 probe     # перечитать каналы (read-only) и дописать то, что изменилось
```

`publishing\msix\build-msix.ps1` тоже пишет в учёт: собранный им Store-пакет появляется в `builds.json`
последним шагом. Консоль сборки `msstore` остаётся read-only: учёт подтверждает рукой
(`confirm`) с публичной страницей как свидетельством.

### Заметка автора: белый список антивирусов

Пользовательская сторона предупреждений - страница `site/trust.html` (13 языков, контракт
`INSTALL-TRUST`). Авторская сторона живёт здесь, а не на пользовательских страницах: если новая сборка
снова ловит `IDP.Generic`, можно подать файл в
[Avast/AVG Whitelisting Program](https://businesshelp.avast.com/Content/Products/General_Help/Whitelisting/WhitelistingProgram.htm),
чтобы будущие сборки проходили без ручной подачи каждой.

---

## Шпаргалка

```
правка кода        ->  .\build.ps1 -Commit -Message "..."        (бесплатно, [skip ci])
готов публиковать  ->  .\release.ps1            (preflight, проверить чек-лист)
                   ->  .\release.ps1 -Push      (тег -> платная сборка GitHub -> Release)
                   ->  пройти пункты 2-6 чек-листа
```
