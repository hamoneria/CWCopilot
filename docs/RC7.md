# CWCopilot 1.0.0-rc.7

[English guide](../README.md) · [Русское руководство](../README.ru.md) · [RC6](RC6.md)

## English

**Update the Windows station to get the cancellation fix.** The QSO and AI robots now check for cancellation after waiting for an event and immediately before sending a command. Previously, a cancelled timer could be mistaken for the end of the listening interval and trigger another CQ request.

When a session times out, the station keeps a confirmed passive receiver running. An explicit STOP still stops the station. A request already handed to the station may be in progress. Check the station status after stopping.

Android uses version code 4 and the same station protocol. The Windows installer version is 0.99.7. Verify each download against `SHA256SUMS.txt`. The Windows files have no Authenticode signature. This preview is intended for supervised testing. Start with a [training contact](SIMULATION.md).

## Русский

**Для исправления отмены обновите станцию Windows.** QSO-робот и AI-робот проверяют отмену сразу после ожидания события и перед отправкой команды. Раньше отмену таймера можно было принять за окончание прослушивания и отправить лишний запрос CQ.

Когда время сеанса истекает, станция сохраняет пассивный приём, если он подтверждён. Явная команда STOP по-прежнему останавливает станцию. Ранее переданная команда уже может выполняться. После остановки проверьте состояние станции.

Код версии Android повышен до 4, протокол станции сохранён. Версия установщика Windows — 0.99.7. Сверяйте загрузки с `SHA256SUMS.txt`. У файлов Windows нет подписи Authenticode. Это предварительная версия для испытаний под наблюдением оператора. Начните с [учебной связи](SIMULATION.md).
