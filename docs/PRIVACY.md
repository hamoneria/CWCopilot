# Privacy of test and diagnostic data

## Never commit

- real callsigns, operator identities, QTH, locators, email addresses, or ADIF;
- API keys, access tokens, passwords, private keys, or secret-store contents;
- absolute local paths, usernames, network addresses, or remote-access data;
- raw off-air recordings and CAT traces;
- COM ports, serial numbers, and identifiers from a real station.

## Acceptable public data

- reserved synthetic callsigns such as `XX0TEST`;
- fictional QTH and locator values;
- data generated entirely inside a test;
- relative paths or paths returned by the system temporary-directory API;
- manually reviewed fixtures named `*.example.adi` or `*.synthetic.wav`.

The CLI may display friendly device names during an interactive diagnostic
session, but does not persist internal WASAPI endpoint IDs.

`doctor` writes a private report under `local/diagnostics`. It may contain device
names and COM ports needed for troubleshooting. Git ignores this directory, but
the operator must still review a report before sharing it.

Station profiles are private because they can contain callsigns, exact CAT/audio
identifiers, band limits, and installation details. They are excluded from
diagnostic archives and from Git.

AI settings store only provider/model/endpoint metadata and a harmless
credential ID. The user's API key is stored separately in Windows Credential
Manager. It is never written to JSON, logs, command-line arguments, fixtures, or
the GUI after entry. Operator profile fields are sent only when each field has
been explicitly allowed; the default sends none of them.

The AI transport:

- never includes a provider response body in exceptions or logs;
- disables redirects so `Authorization` cannot move to another host;
- permits plain HTTP only for loopback endpoints;
- uses only synthetic `XX0TEST`/`XX1TEST` content for connection tests;
- requires a separate, default-off permission before sending decoded radio text;
- records only metadata and decision codes in AI audit journals.

Before every commit, run:

```powershell
./scripts/Test-PublicRepository.ps1
git diff --cached
```

Automated checks reduce risk but never replace a manual review of context,
recordings, binary files, and staged changes.

## Проверяемый набор публичных исходников

`scripts/Test-PublicRepository.ps1` проверяет каждый текстовый файл из списка
Git (отслеживаемые и новые неигнорируемые файлы), независимо от расширения.
Это включает ресурсы перевода, HTML/CSS/JavaScript, Kotlin, сценарии и файлы
без расширения. Отчёт содержит только относительный путь, номер строки и
вид проблемы. Содержимое найденного секрета в отчёт не попадает.

Запрещены приватные каталоги, результаты сборки, ключи, сырые журналы и
записи, а также ссылки/junction, способные вывести копирование за пределы
исходного дерева. Неизвестные двоичные файлы не проходят проверку.
Три проверенных двоичных ресурса (значок, изображение бренда, Gradle wrapper)
перечислены с SHA256 в `packaging/public-binaries.json`; изменение любого из
них требует новой проверки. В изображении бренда отсутствуют текстовые/EXIF
метаданные. Файл манифеста не является автоматическим разрешением публиковать
новый двоичный материал: его происхождение и содержимое сначала проверяет человек.

Для синтетических установок используются `XX…`, `COM900`–`COM999`,
вымышленные станции в `AA00`/`AA01`, loopback и документационные IP-сети,
адреса в доменах `.invalid`/`.test`/`example.*`. Эти обозначения не являются
данными оператора или обещанием существования реальной станции.

Проверка самого сканера:

```powershell
./scripts/Test-PublicSourceScanner.ps1
```

Локальный исходный архив создаёт `scripts/Export-PublicSource.ps1`. Он копирует
только проверенный набор файлов, повторно проверяет снимок, сохраняет отдельный
`*.manifest.sha256` рядом с ZIP и сверяет каждую запись архива. Сам манифест
не становится исходником и не дублируется при повторной упаковке. Архив не содержит `.git`,
локальных профилей, журналов, секретов или результатов сборки. Создание архива
не выполняет staging, commit, push или публикацию. Чистую сборку нужно проверять
из распакованного архива после завершения изменений исходников.
Сценарий `scripts/Test-PublicSourceRoundTrip.ps1` проверяет весь круг: ZIP,
чистая распаковка, пустой Git-репозиторий без staging, повторная проверка
приватности и повторная упаковка с теми же файлами и контрольными суммами.
