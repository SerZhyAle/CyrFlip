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

## РЕЛИЗ - `scripts\release\Invoke-ReleaseChain.ps1` / `release.ps1`

Релиз - единственное место, где осознанно тратятся платные минуты GitHub (упаковка в `.github/workflows/release.yml`; сборки публикуются неподписанными, пакет MSIX подписывает Microsoft Store при сертификации) и делаются внешние публикации.

```powershell
.\scripts\release\Invoke-ReleaseChain.ps1 -Version <ver> -DryRun  # до тега: проверка контрактов, рендер, коммит, preflight
.\scripts\release\Invoke-ReleaseChain.ps1 -Version <ver>          # полная цепочка: preflight -> тег -> GitHub -> MSIX -> winget -> черновик Store
.\scripts\release\Invoke-ReleaseChain.ps1 -Version <ver> -Resume  # продолжить после сбоя с упавшего шага без повторного тега

.\release.ps1                       # только PREFLIGHT: проверки + локальный build/test + печать чек-листа
.\release.ps1 -RequireFreshHelp     # потребовать свежие скриншоты справки (по умолчанию устаревшие принимаются)
.\release.ps1 -Offline              # PREFLIGHT без сетевых проверок (origin, Store, контракты)
.\release.ps1 -SkipStoreChannel     # PREFLIGHT без чтения состояния Store (шаг Store остаётся ручным)
.\release.ps1 -SkipContractLag      # пропустить быструю проверку отставания контрактов
.\release.ps1 -Push                 # после зелёного preflight: создать тег vX и запустить сборку на GitHub
```

### Коды возврата preflight (`CHECK-VERDICT`)
- `0`: PASS - все проверки пройдены, локальный билд и тесты зелёные, чек-лист распечатан.
- `1`: FAIL - дефект (отставание контракта, дрейф текстов релиза, упали тесты, не сошлись зеркала описания в Store или CSV).
- `2`: NOT VERIFIED - проверка не смогла завершиться (отсутствует `dotnet`, недоступен `origin` без флага `-Offline`, etc.).
- Последней строкой в stdout всегда выводится строка вердикта: `release-preflight <ver>: PASS|FAIL (n)|NOT VERIFIED (n)`.


### Что делает `-Push`
1. Создаёт **пустой коммит** `release: vX.Y.Z` (якорь без `[skip ci]`).
2. Ставит тег `vX.Y.Z` и пушит ветку + тег.
3. Тег запускает `release.yml` → неподписанные ZIP (`x64` + `x86`) + `.sha256` + GitHub Release.
4. Записывает в учёт релизов (`dev/releases/builds.json`, kind `release`) и событие канала
   GitHub `submitted` - остальные шаги каналов записывает `Invoke-ReleaseChain.ps1` или чек-лист (см. `scripts\release-ledger.ps1`).

### Защита от двойной оплаты и потери времени
- `ci.yml` запускается только вручную (Actions -> CI -> Run workflow, S0081): ни пуш в `main`, ни
  pull request, ни тег его не запускают. Платит только `release.yml` по тегу.
- Между релизами работают только проверки до 5 секунд (`.\build.ps1 -Fast`), а полный прогон тестов
  автоматически запускается ночью на отдельной копии дерева (`scripts\release\Invoke-NightlyTests.ps1`).
- Устаревшие скриншоты справки по умолчанию принимаются без 27-минутной перегенерации (отметка пишется в `dist\help-stale-accepted.jsonl`; для строгой проверки есть `-RequireFreshHelp`).

### Единый источник «Что нового» и каналы
Тексты «Что нового» на 13 языках Store правятся в одном файле `publishing\release-notes\<ver>.txt`. Скрипт
`scripts\release\Render-ReleaseNotes.ps1` обновляет из него `publishing\msix\store-listing-export.csv`,
`publishing\msix\listing\uk.txt`, `publishing\winget\SerZhyAle.CyrFlip.locale.*.yaml` и `README*.md`, после чего
обновляет зеркала и import-CSV. Цепочка `Invoke-ReleaseChain.ps1` автоматически ждёт GitHub Release, проверяет SHA-256,
собирает MSIX (`publishing\msix\build-msix.ps1`), отправляет PR в `winget-pkgs` с заполненным телом, готовит
неотправленный черновик в Microsoft Store через `publishing\msix\Invoke-StoreSubmission.ps1` (подтверждение отправки
требует явного `-CommitStore` и ручного ввода `<StoreId> <MsixVersion>`) и печатает итог учёта.
> Если машинный канал Store недоступен (код `2`), цепочка печатает ручную инструкцию для Partner Center и продолжает без ошибки. Детали: [publishing/msix/README.md](publishing/msix/README.md), [STORE_PUBLISHING.md](STORE_PUBLISHING.md).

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
