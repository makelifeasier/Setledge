# Performance checks

Run these commands on Windows with the .NET 10 SDK. The UI probe uses a disposable profile and synthetic rows. The hidden run checks the number of results after every query. Omit `--hidden` for a visible run with screenshots and more checks.

```powershell
dotnet build Setledge.slnx -c Release
dotnet run --project tools/StageBenchmark -c Release --no-build
dotnet run --project tools/ShelfUiProbe -c Release --no-build -- .\src\Setledge\bin\Release\net10.0-windows\Setledge.dll --hidden
```

## Local measurements for 2.3.0

Both builds used the same Windows PC, Release configuration and .NET 10 SDK. The starting build used the 2.2.3 logic after moving it into the standalone solution. Five warmups preceded 40 timed samples for each row. Times are in milliseconds. Small measurements can vary considerably between runs.

| Operation | Before P50 / P95 | After P50 / P95 |
| --- | --- | --- |
| Filter 1,000 rows down to 500 at 150% DPI, hidden window | 24.18 / 30.21 | 13.42 / 17.31 |
| Renew retention for 5,000 temporary rows | 13.4870 / 19.3233 | 0.9889 / 1.5938 |
| Read the title 100 times with 65,536 trailing ASCII characters after the first line | 7.8083 / 8.8329 | 0.0046 / 0.0050 |
| Reject one duplicate among 1,000 file paths | 0.0007 / 0.0032 | 0.0008 / 0.0013 |
| Add a group of 100 paths to 1,000 | 0.0213 / 0.0297 | 0.0308 / 0.0342 |

Filtering excludes deferred painting. The retention test measures bookkeeping after a successful drag. The faster lookup trades a temporary set for repeated scans, increasing median managed allocations from 248 to 117,184 bytes for that batch. First-line extraction reduced median managed allocations from 26,233,600 to 4,800 bytes across 100 reads. The last two operations were unchanged in implementation and showed no consistent gain. None of these timings measure end-to-end drag latency or startup time.

## Test coverage

The independent solution includes the native tests and the Windows desktop smoke harness. The original Avalonia suite belongs to the [upstream baseline](https://github.com/ZheLZZ/DropShelf/tree/946bf2113d46ac5dd4428c740716b2a35cd1597d/tests/DropShelf.Tests). It exercises a different executable. Its 26 tests passed separately before the split.
