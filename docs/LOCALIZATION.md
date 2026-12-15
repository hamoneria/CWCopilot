# Localization

Панель оператора в браузере поддерживает русский, английский и немецкий языки. При первом открытии она использует язык браузера. Выбор внизу страницы применяется к открытой панели и сохраняется в этом браузере. Позывные, сообщения CW и черновики отображаются в исходном виде.

Desktop ships with `System`, English (`en`, neutral fallback), Russian (`ru`) and German (`de`).
The choice is stored in the private user settings directory and applies after Desktop restart.
The main operator shell, settings, connection/station profiles, notifications, simulator,
operating modes and stable Agent event descriptions use the same resource catalog. Detailed
Agent/CLI diagnostics keep stable event codes and are being migrated separately; protocol
consumers must never parse human-readable text.

Resources live in `src/CWCopilot.Desktop/Resources`: `Strings.resx` is the English neutral
source; culture files use `Strings.<culture>.resx`.

Agent events contain a stable language-neutral `code` such as `cw.decoded`,
`safety.stop_requested` or `operator.lease_acquired`. Human-readable Agent messages remain for
backward compatibility; clients should prefer `code` for filtering and localized presentation.

## Contributing a translation

1. Copy `Strings.resx` to `Strings.<culture>.resx` (for example,
   `Strings.fr.resx` or `Strings.pt-BR.resx`).
2. Translate only `<value>` nodes. Do not rename `<data name="…">` keys.
3. Preserve placeholders (`{0}`, `{1}`, and so on), CW tokens, model names and protocol codes.
4. Run `dotnet test` and the public-repository check.
5. Submit the `.resx` in a pull request. The build creates the satellite resource assembly;
   Desktop discovers it and adds the language to the selector automatically. No C# or XAML
   change is required.

Symbolic resource keys must match the neutral catalog. Source-text compatibility keys may be
omitted: an incomplete community translation safely falls back to English, never to an
installation-specific value. Translations must not contain callsigns, paths, addresses, tokens
or installation-specific data. Runtime loading of arbitrary loose translation files is
intentionally unsupported; translations are reviewed, tested and built from a pull request.
