# CWCopilot 1.0.0-rc.6

[English guide](../README.md) · [Русское руководство](../README.ru.md)

## English

The station checks that the current CW receiver and audio monitor are still active before resuming an open QSO. It preserves the phase, start time and confirmed messages across an operator handoff. A reception break, STOP or expired contact still prevents automatic continuation.

The Android panel uses a thread-safe socket set compatible with API 23 and releases connections on shutdown. The planned release includes Windows x64 portable EXE, ZIP with guides, per-user MSI (0.99.6), Android APK (version code 3), source ZIP and a separate SHA-256 list. Verify each available file against the list. Windows packages lack Authenticode signatures.

This is a test candidate. Verify installation and upgrades on an isolated system. Training tests do not certify hardware operation, real-world decoding, external integrations or long unattended runs. External AI and notification providers may charge for use.

## Русский

Перед возобновлением открытого QSO сервер проверяет приём CW на нужной частоте и работу аудиомонитора. При смене оператора сохраняются фаза, время начала и подтверждённые реплики. Разрыв приёма, STOP и просроченный обмен по-прежнему препятствуют автоматическому продолжению.

Панель Android использует потокобезопасный набор сокетов с поддержкой API 23 и закрывает соединения при остановке. Плановый комплект включает EXE для Windows x64, ZIP с инструкциями, пользовательский MSI 0.99.6, Android APK с кодом версии 3, ZIP исходников и отдельный список SHA-256. Сверяйте каждый полученный файл по списку. Подпись Authenticode у пакетов Windows отсутствует.

Установку и обновление проверяйте на изолированной системе. Учебные проверки не подтверждают работу оборудования, качество декодирования в эфире, внешние интеграции или длительную автономную работу. AI и сервисы уведомлений могут быть платными.
