# Classifications.Net

## Purpose

AI-powered document classification and analysis platform. Extracts and classifies structured metadata from PDF documents using Google Gemini AI. Supports single-document and batch processing, flexible user-defined schemas, and Google Drive integration. Bilingual support (Hebrew/English).

## Architecture

```
Blazor WebAssembly Frontend (Client)
   │  (JS interop: Google OAuth token client)
   │
Azure Functions API (/api/*)
   │
External APIs:
 - Google Drive API (also called directly from the client for folder/file listing)
 - Google Gemini API (v1beta)
 - Google OAuth 2.0
```

## Solution Structure

| Project | Type | Description |
|---------|------|-------------|
| `Classifications.Net.Client` | Blazor WebAssembly (.NET 9) | Frontend SPA — pages, components, services, prompt schemas |
| `Classifications.Net.Api` | Azure Functions Isolated (.NET 9) | Backend API — Gemini integration, Drive access, batch processing |
| `Classifications.Net.Shared` | Class Library (.NET 9) | Shared models and request/response DTOs |
| `Classifications.Net.Tests` | xUnit test project (.NET 9) | Unit/integration tests for client batch logic (xUnit + Moq) |

## Key Directories

- `Classifications.Net.Api/Functions/` — HTTP-triggered Azure Functions (endpoints)
- `Classifications.Net.Api/Services/` — Gemini API, Google Drive, batch processing services
- `Classifications.Net.Client/Pages/` — Razor pages (main page: `Home.razor` / `Home.razor.cs`)
- `Classifications.Net.Client/Components/` — Reusable Razor components
- `Classifications.Net.Client/Services/` — Frontend services (auth, analysis, export, storage)
- `Classifications.Net.Client/Helpers/` — Stateless helpers (batch timeout, file size validation, missing batch file detection, time formatting)
- `Classifications.Net.Client/Models/` — Frontend-specific models (AppSettings, AnalysisResult)
- `Classifications.Net.Client/PromptSchemas/` — Pre-configured JSON schemas for document analysis
- `Classifications.Net.Shared/Api/` — Request/Response DTOs
- `Classifications.Net.Shared/Models/` — Core domain models (Analysis, DriveFile, BatchJob, PromptSchema)

## Frameworks & Dependencies

**Backend (API):**
- .NET 9.0, Azure Functions Worker v2, Application Insights

**Frontend (Client):**
- .NET 9.0 Blazor WebAssembly, Bootstrap CSS, JavaScript Interop

**Shared:** Pure C#, no external dependencies

**Tests:** xUnit, Moq, coverlet

**External APIs:** Google Gemini API (gemini-3-flash-preview default), Google Drive API, Google OAuth 2.0

## Key Services

**API:**
- `IGeminiService` — Gemini API primitives (file upload, analysis, deletion)
- `IGeminiBatchService` — Batch orchestration (context caching, JSONL, status polling)
- `IGeminiSequentialService` — Single document analysis flow
- `IGoogleDriveService` — Drive file download with token fallback

**API endpoints** (`Functions/`): `GET welcome`, `POST analyze`, `POST|DELETE batch/cache`, `POST batch/upload`, `batch/jsonl`, `batch/submit`, `batch/status`, `batch/results`, `batch/cancel-all`, `batch/cleanup`, `batch/delete-all-files`

**Frontend:**
- `IGoogleAuthService` — OAuth token management
- `IGoogleDriveService` — Drive folder path resolution and PDF listing (client-side)
- `IAzureDocumentAnalyzerService` — Single-document analysis via the API (with retries)
- `IAzureBatchAnalyzerService` — Batch processing via the API
- `IPromptGeneratorService` — Generates Gemini prompts from schemas
- `IGeminiResponseParserService` — Parses Gemini JSON responses
- `ICsvExportService` — CSV export of results
- `ISchemaStorageService` — Browser local storage for schemas
- `ILocalStorageService` — Generic wrapper over browser `localStorage`
- `IPostProcessingService` — Client-side post-processing of analysis results (address normalization: US states, Canadian provinces, UK regions → abbreviations; country names → USA/UK; city variants like "Washington D.C." → "Washington, DC"). Also generates a `coms_title` field for Communication Documents by combining document type, contributors, recipient, and date (format: "{type} from {contributors} to {recipient}, {date}"). Runs after Gemini response parsing. Controlled by `EnablePostProcessing` on the schema (stored in the schema JSON in local storage; has no effect on the Gemini prompt). Applied per-file in sequential runs and over all results in batch runs.

## Build & Deploy

```powershell
# Dev: start both API and frontend
./start-dev.ps1

# Build frontend
dotnet publish ./Classifications.Net.Client -c Release -o ./publish

# Build API
dotnet publish ./Classifications.Net.Api -c Release -o ./api_publish
```

**CI/CD:** GitHub Actions → Azure Static Web Apps
**Trigger:** Push/PR to `main`
**Deployment:** Blazor app as static files + Azure Functions API backend
**Pipeline:** `.github/workflows/azure-static-web-apps-lively-pebble-074d00403.yml`

## Dev Ports

- API: `http://localhost:7071`
- Frontend: `https://localhost:7219` (HTTPS) / `http://localhost:7218`

## Key Technical Details

- **Backend:** Azure Functions only (the Google Apps Script backend was removed)
- **File uploads:** Resumable upload protocol to Gemini; polling for file activation (12 attempts, 1s delay)
- **Batch processing:** Gemini Batch API with chunked uploads (default 50 files/chunk; no file-count limit in code). A chunk in which every file fails to upload aborts the run with the first Gemini error.
- **Gemini file storage:** The File API holds at most 20 GB per project; files expire after 48 hours. After each batch run, `CleanupTrueBatchResourcesAsync` deletes the uploaded PDFs, the JSONL input and the batch output file (in chunks of 50 via `batch/cleanup`). The "Delete Gemini Files" button calls `batch/delete-all-files` repeatedly (one page of up to 100 files per call) to delete every stored file for the API key.
- **Folder range runs:** Stop after 2 consecutive failed folders (`MaxConsecutiveFolderFailures` in `Home.FolderRange.cs`), since such failures usually share an account-level cause. After a folder's run, files with no result (missing from batch results or with a retryable error, via `UnprocessedFilesHelper`) are retried once; results are then auto-saved once per folder (the batch/sequential flows skip their own auto-save while `isFolderRangeRunning`). Files still unprocessed are stored in `FolderRangeProgress.PartialFolders` and listed in a warning notice; the folder is still marked complete.
- **Context caching:** Gemini prompt caching with 2-hour TTL to reduce API costs
- **Retry strategy:** Exponential backoff (3 retries, 1s initial delay) for transient failures
- **Timeouts:** Client → API HttpClient 5 minutes; API → Gemini HttpClient 10 minutes; file activation polling ~12 seconds
- **State management:** Browser `localStorage` only — no server-side session state
- **Drive folder paths:** Users specify Google Drive folders as human-readable paths (e.g., `My Drive/Folder1/Sub` or `Shared with me/Project/Docs`). The frontend resolves these to Drive folder IDs via the Google Drive API before listing files.
- **Schemas:** User-configurable JSON schemas define what metadata to extract from documents
- **Max Files setting:** `MaxFilesToProcess` defaults to 0, meaning "process all files." The call sites convert 0 to `null` before passing to `ListPdfFilesInFolderAsync(int? maxFiles)`, which skips the `.Take()` call when `maxFiles` is null, returning all files. Any positive value limits the count.
- **Sampling mode:** Optional setting that collects sample files by visiting each sub-folder under the Drive folder path and taking the first 2 PDF files from each. Works with both sequential and batch analysis.
- **Sequential cancellation:** Cancel button triggers `CancellationTokenSource`, aborting the in-flight HTTP request immediately on the client side. Remaining files are skipped. The `finally` block marks any in-progress file entries as stopped so UI spinners clear correctly.
- **Batch cancellation:** Cancel button cancels the `CancellationTokenSource`, stops the timeout timer, and resets batch state (`CancelBatchProcessing` in `Home.Batch.cs`).
- **Missing batch files detection:** After batch completion, `DetectMissingBatchFiles()` compares the files sent (`currentBatchFileMap`) against files returned (union of `results` and `errors` by file ID). Any files present in the sent map but absent from results are stored in `missingBatchFiles`. A "Retry Missing (N)" button appears in the `ResultsDisplayComponent` header (left of Import Results) allowing users to re-run batch analysis for just those files. Uses `pendingRetryFiles` to pass the file list into the existing `StartBatchAnalysis(isRetry: true)` flow, which preserves prior results and appends new ones.

## Testing

`Classifications.Net.Tests` (xUnit + Moq) covers batch result parsing and missing-batch-file detection. Run with:

```powershell
dotnet test ./Classifications.Net.Tests
```

There are no API project tests. Runtime diagnostics rely on retry logic, structured logging (Application Insights), and a health endpoint (`GET /api/welcome`).

## Conventions

- Service registration via dependency injection in `Program.cs` (both projects)
- Interface-based service design (`IService` → `Service`)
- XML doc comments on public APIs
- DTOs in Shared project for API communication
- Razor component code-behind pattern (`.razor` + `.razor.cs`)
