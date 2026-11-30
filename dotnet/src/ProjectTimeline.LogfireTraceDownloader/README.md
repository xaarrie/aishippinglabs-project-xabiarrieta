# Logfire trace downloader

Download the retained records of one trace without starting the web application or invoking a model.

```sh
dotnet run --project dotnet/src/ProjectTimeline.LogfireTraceDownloader -- --help
dotnet run --project dotnet/src/ProjectTimeline.LogfireTraceDownloader -- --trace-id <32-hex-characters> --output trace.json --config-file <configuration-path>
```

Authentication uses `LOGFIRE_READ_TOKEN` (or `Logfire__ReadToken`) from the environment, or `Logfire:ReadToken` in an explicitly supplied JSON configuration. A launch-settings file can provide the same environment-variable names in one unambiguous profile. A write token is never substituted for a read token. Never pass token values as arguments. The application loads configuration; it does not print its contents.

The default region is `eu`; use `--region us` for a US project. Only the official regional HTTPS query endpoint is used, with redirects disabled. The optional `--since <ISO-8601>` restricts the search window; otherwise all retained history is eligible. Querying an old trace can consume more query budget than a narrow window.

The JSON output contains the trace identifier and its records. Recognized credential fields, embedded authorization values and the configured read token are redacted before writing. A free-text value containing recognized credentials is replaced entirely, including when it contains multiple JSON fragments; surrounding unrelated records remain present. Ordinary text without recognized credentials is preserved. This is not a guarantee of detecting every unknown secret in arbitrary text. No raw records or remote error bodies are printed to the console.

The downloader makes one bounded query, without automatic retries. It refuses to write a potentially incomplete result when the 10,000-record query ceiling is reached or the response exceeds 16 MiB. Existing output files are never overwritten. Failed queries and invalid responses leave no output file.

Exit codes: `0` success or help, `2` invalid arguments/configuration, query or output failure, `3` trace not found in the selected window, `130` cancellation. This command queries existing traces only; it cannot reconstruct traces that were never exported.
