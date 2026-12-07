# IDCam Low-Latency Optimization — Implementation Report

## Status

Implemented an independently scheduled, bounded frame fan-out for the WPF preview and Virtual Camera, then added MMCSS scheduling and split writer timings after reviewing the live log. The changed app project builds and all .NET tests pass. A full-solution build after the latest change could not copy test-output DLLs because the running IDCam process holds them open. This is a scoped implementation, not a claim that the entire end-to-end optimization program is complete: no comparable before/after performance baseline or physical-device/consumer measurement is available.

## Files changed

- `src/IDCam.App/Preview/LatestFrameFanOut.cs` — bounded two-consumer fan-out, three reusable reference-counted frame buffers, one latest pending slot per consumer, independent workers, reset barrier, and submitted/dropped/replaced counters.
- `src/IDCam.App/ViewModels/CameraViewModel.cs` — route processed frames through the fan-out; reset it on closed sessions and dispose it during shutdown.
- `src/IDCam.VirtualCamera/VirtualCameraService.cs` — MMCSS Capture registration on the writer worker and separate lifetime/window timing for shared write, composition, and total writer work.
- `tests/IDCam.App.Tests/LatestFrameFanOutTests.cs` — slow-consumer isolation and reset/lifetime concurrency tests.
- `LATENCY-OPTIMIZATION-IMPLEMENTATION-REPORT.md` — this report.

The repository has no `.git` directory, so Git status, diff, and checkpoint creation were unavailable. Before editing, `CameraViewModel.cs` and `VirtualCameraService.cs` were backed up under the current user's temporary directory (`IDCam-pre-fanout-20261206-203512` and `IDCam-pre-mmcss-20261206-211817`). No other existing source file was overwritten.

## Fan-out design and ownership

The decoder/pipeline callback copies a valid BGRA frame once into a free slot from a fixed three-slot pool. That slot is published to each consumer's single pending slot with one reference per consumer. A newer frame replaces a consumer's pending reference and releases the old one. Each consumer's worker releases its reference only after the existing consumer call returns. A buffer cannot be reused while either worker or the producer still owns a reference. When all three slots are busy, the incoming frame is counted as dropped instead of creating an unbounded queue.

Reset increments the session generation, drops pending references, and waits for already-running callbacks to finish. Workers recheck the generation immediately before invoking a consumer. Shutdown drops pending references and joins both workers. Each worker catches consumer exceptions so one failed callback does not kill the other delivery path.

This adds a dedicated shared-frame copy before the existing Preview and Virtual Camera inbox copies. It moves the consumer-copy work off the decoder callback and separates the consumers' waits, but it does not yet remove all duplicate copies. Three 1080p BGRA buffers use about 23.7 MiB when allocated; memory grows only when a slot first needs a larger frame size, not once per frame. Pool exhaustion behavior is bounded drop, and no stress benchmark was run to quantify its frequency.

## Other pipeline areas reviewed

- **Frame pipeline:** the current implementation already has identity pass-through, bounded latest-frame processing, reusable buffers, sequence/generation checks, validation, and worker exception handling. It was not changed.
- **WPF preview:** current `PreviewCore` already uses a single scheduled UI flush, latest pending frame, reusable role-swapped buffers, and generation-aware clear. It was not changed. Preview age, dispatcher wait, and draw-duration histograms are not yet exposed.
- **FFmpeg/scrcpy:** the current FFmpeg arguments already request `-flags low_delay`, small `-probesize`, zero `-analyzeduration`, `-fps_mode passthrough`, and packet flushing. Source comments record why `-fflags nobuffer` is avoided. Hardware acceleration remains opt-in. No decoder configuration change was made without stream/device evidence.
- **Virtual Camera/shared memory:** current service already uses a dedicated worker and single latest-frame inbox; frame composer has a no-transform path. The writer worker now tries to register with Windows MMCSS `Capture` scheduling, with default-priority fallback. Timing logs separately measure shared-memory write, compose, and total worker duration, with lifetime and 5-second-window maxima plus counts above 3 ms. No shared-memory layout, protocol, native interface, rotation, or color behavior was changed.
- **Latency instrumentation:** the fan-out adds internal submit/drop/replace counters. The Virtual Camera logs write/compose/worker timing separately. Cross-stage timestamps, bounded latency percentiles, and frame-age data remain unimplemented. Android and Windows clocks were not combined.
- **SIMD, Rust FFI, and hardware decode:** no CPU profile or representative device benchmark identified a hot kernel. No Rust or SIMD change is justified by the available measurements. Hardware decode remains opt-in because GPU-to-CPU transfer costs depend on the device and FFmpeg build.

## Validation

- `dotnet clean .\IDCam.slnx -c Release` — passed.
- `dotnet restore .\IDCam.slnx` — passed; dependencies were already restored.
- `dotnet build .\IDCam.slnx -c Release --no-restore` — passed with 0 warnings and 0 errors.
- `dotnet test .\IDCam.slnx -c Release --no-build` — passed: 801 tests across six test assemblies, 0 failures, 0 skipped.
- Native CMake Release: `native_tests` and `mf_tests` — CTest 2/2 passed.
- Native MSVC AddressSanitizer build: `native_tests` and `mf_tests` — CTest 2/2 passed. The Visual Studio ASan runtime directory had to be added to `PATH` for the test processes.
- UBSan was not run; the installed MSVC toolchain does not provide the GCC/Clang UBSan mode used by the earlier baseline.

For the follow-up change, the app project Release build passed with 0 warnings and 0 errors, the rebuilt Virtual Camera test project passed 101/101, and the full no-build solution test run passed 801/801. The full solution build was also attempted, but its final copy-to-test-output step failed because running `IDCam.exe` PID 40820 had loaded and locked the App test output DLLs. The running application was left untouched.

## Performance results and remaining validation

Log diagnosis on 2026-12-06: at 21:16:00, the Virtual Camera's lifetime worker maximum rose to 26.54 ms while the 5-second interval was about 29.9 FPS. That sample reported 2.32 ms lifetime worker average, 2.28 ms lifetime Submit-copy average, 0.135 ms maximum Submit-lock wait, pending 0, and 1 replaced frame out of 10,906 submitted. At 21:26:32, the old running binary reported 30.0 FPS, lifetime writer average 3.19 ms, lifetime writer max 46.02 ms, lifetime Submit-copy average 3.20 ms, maximum Submit-lock wait 5.308 ms, pending 0, and 1 replaced frame out of 29,024 submitted. The averages and maxima are lifetime-to-date, while FPS is the latest 5-second interval. This indicates rare wall-clock stalls and a rising average copy cost; the log does not identify whether the cause is memory bandwidth/page faults, OS scheduling, or another system load. The worker duration includes composition when transforms are active.

No comparable before/after benchmark was run. There is no captured baseline for CPU, RAM, frame age, or p50/p95/p99 latency. MMCSS registration and the new split measurements have not yet been observed in a restarted application because the currently running process still has its previous assemblies loaded. No performance figures are inferred from unit-test timing. The tests are synthetic/concurrency tests, not Android, Media Foundation, or DirectShow throughput measurements.

Still needed for a full end-to-end result: representative 1080p30/60 and 720p60 runs; source/received/decoded/drawn/written FPS; rolling frame-age and latency percentiles; CPU/RAM comparison against a controlled baseline; prolonged streaming and pool-exhaustion measurements; Android device validation; and real Media Foundation/DirectShow consumer reconnect and slow-reader tests. No Windows UI or physical camera presentation latency was measured.

## Risks and verification instructions

The additional fan-out copy and up-to-three-frame pool can increase memory bandwidth and resident memory; whether source-callback latency improves under real 1080p load needs measurement. The consumers still make their own inbox copies. MMCSS may reduce scheduling jitter but cannot guarantee every frame completes below 3 ms because Windows is not a hard real-time OS. Restart the app to verify the new shared-write, compose, and 5-second window metrics before deciding on further changes. Do not use realtime priority or change resolution/shared-memory ABI to force the threshold.

To reproduce the managed validation, run the four `dotnet` commands above. For native Release tests, configure `native/vcam` with `IDCAM_VCAM_TESTS=ON`, build `native_tests` and `mf_tests` in Release, then run CTest. For MSVC ASan, configure with `/fsanitize=address /Zi /EHsc`, link executables with `/DEBUG`, and include the matching Visual Studio `clang_rt.asan_dynamic-x86_64.dll` directory in `PATH` when running CTest.

## Follow-up instrumentation and preview-resolution evaluation (2026-12-06)

The follow-up fixed a misleading streamer summary: the streamer counted decoded frames, but its separate `StreamMetrics` instance never received the downstream callback count. The live 5-second streamer report now records decoded FPS, downstream callback FPS and duration, socket-read maximum, decoder-stdin write time, and the existing decoder-lag estimate. Reports are enabled at Information level and queued to the thread pool at most once per interval, so logging does not synchronously wait inside the frame callback.

`FramePipeline` now emits a separate bounded 5-second report for output FPS, drops, pending frame, processing duration, and callback duration. Preview/fan-out diagnostics measure the shared fan-out copy, PreviewCore buffer copy, WPF `WritePixels`, drawn/skipped frames, and current frame dimensions. The Virtual Camera keeps its existing independent submit-copy/shared-memory-write metrics. These are processing-stage durations, not Android-to-receiver frame age.

A separate preview downscale was evaluated synthetically at 1920x1080 to 1280x720 using the existing managed bilinear `FrameComposer`: 50 measured iterations averaged 8.582 ms (p95 9.428 ms). One full 1080p BGRA copy averaged 1.074 ms (p95 1.751 ms) in the same harness. This is not an end-to-end or UI benchmark, but it shows that this CPU scaler adds substantially more work than the copy it might replace. Therefore no CPU preview downscale was enabled; preview and Virtual Camera retain the stream output resolution. GPU/UI scaler evaluation remains open.

Managed verification after these changes: `dotnet build IDCam.slnx -c Release --no-restore` succeeded with 0 warnings and 0 errors. `dotnet test IDCam.slnx -c Release --no-restore` passed 802 tests across six test projects. App tests required disabling default WPF Page discovery in the test project because its linked XAML files are data-only test inputs; the XAML files remain copied and covered as content. The app was rebuilt to `src/IDCam.App/bin/Release/net10.0-windows/IDCam.exe` and launched at 22:17 local time. Hardware streaming has not yet been measured with the new build; live stage reports appear only after a stream runs.

The test/build output used a temporary `BaseOutputPath` to avoid replacing assemblies held open by IDCam. The normal app output was then rebuilt after confirming no IDCam process was running. The repository directory has no `.git` metadata; edited source files were backed up under `D:\Projects\Backup\IDCam-latency-20261206-220828` before the changes.

## Release and installer package built (2026-12-07)

Created a fresh x64 release from the current source. Native x64/x86 components built and replaced `native/vcam/dist` atomically. The solution Release build completed with 0 .NET warnings and 0 errors. All six .NET test projects passed: 802 tests total. `build-release.ps1` published the self-contained application and shared-memory broker, created the complete `artifacts/release/package` folder with its SHA-256 manifest, and generated `artifacts/release/IDCam-Release-win-x64.zip`.

The installer pipeline policy tests passed. Dependency archives came from the verified local cache and their extracted file hashes matched the manifest. Staging validation passed, including required-file/hash checks and path-metadata scans for 20 IDCam binaries. Inno Setup 7.1.1 compiled `artifacts/installer/output/IDCam-Setup.exe` successfully. Size: 158,020,066 bytes. SHA-256: `24A9ADDF6C757C9482914DB37922EC6F38858A273842800C9CEDF9350C7C4699`; a second hash check matched the `.sha256` file.

Native MSBuild emitted the temporary-output warning MSB8029 because its build directory is under `%TEMP%`, plus C4245 at `native/vcam/tools/mfcam_ctl.cpp:213` for signed/unsigned conversion. The native build completed, but these warnings remain recorded and were not changed as part of packaging. The .NET Release build had no warnings.

The previous `artifacts/release`, installer staging, and dependency files were copied before replacement to `D:\Projects\Backup\IDCam-packaging-20261207-155959`. The existing installer output was preserved; this build used a new dated output folder. The generated installer was not run or installed, so this verifies compilation and package contents, not Windows installation/uninstallation behavior. No IDCam test instance was launched by this build.

