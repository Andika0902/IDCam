cmake_minimum_required(VERSION 3.20)
project(idcam_vcam LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
option(IDCAM_VCAM_TESTS "Bangun tes portabel untuk logika murni" OFF)

# Tetapkan CRT sebelum target dibuat agar seluruh target MSVC memakai runtime
# yang sama. Mengubah variabel setelah add_library tidak mengubah target lama.
if(MSVC)
    # DLL dimuat ke proses host (OBS/peramban); hindari dependensi pada VC++ Runtime.
    set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()

add_library(idcam_frame_ops STATIC src/frame_ops.cpp)
target_include_directories(idcam_frame_ops PUBLIC src)

# Lapisan murni backend Media Foundation (format, jam frame, konversi NV12); tanpa Windows API.
add_library(idcam_mf_core STATIC src/mf_convert.cpp)
target_include_directories(idcam_mf_core PUBLIC src)
target_link_libraries(idcam_mf_core PUBLIC idcam_frame_ops)

if(IDCAM_VCAM_TESTS)
    enable_testing()
    add_executable(native_tests tests/native_tests.cpp)
    target_link_libraries(native_tests PRIVATE idcam_frame_ops)
    find_package(Threads REQUIRED)
    target_link_libraries(native_tests PRIVATE Threads::Threads)
    add_test(NAME native_tests COMMAND native_tests)

    add_executable(mf_tests tests/mf_tests.cpp)
    target_link_libraries(mf_tests PRIVATE idcam_mf_core Threads::Threads)
    add_test(NAME mf_tests COMMAND mf_tests)
endif()

if(WIN32)
    add_library(idcam_vcam SHARED src/vcam_filter.cpp src/dll_main.cpp src/slate.cpp idcam_vcam.def)
    target_link_libraries(idcam_vcam PRIVATE idcam_frame_ops strmiids ole32 oleaut32 uuid advapi32 user32 gdi32 winmm)
    target_compile_definitions(idcam_vcam PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
    set_target_properties(idcam_vcam PROPERTIES OUTPUT_NAME idcam_vcam)
    if(MSVC)
        target_compile_options(idcam_vcam PRIVATE /W4 /permissive- /EHsc)
    endif()

    # Alat diagnosis mandiri (tanpa aplikasi IDCam): periksa DLL, pendaftaran COM, enumerasi DirectShow, filter, pin, tipe media, graph, dan frame.
    # Dibangun untuk x64 dan x86; setiap bitness menguji tampilan registri miliknya.
    add_executable(idcam_vcam_diag tools/vcam_diag.cpp)
    target_link_libraries(idcam_vcam_diag PRIVATE strmiids ole32 oleaut32 uuid advapi32 user32)
    target_compile_definitions(idcam_vcam_diag PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
    set_target_properties(idcam_vcam_diag PROPERTIES OUTPUT_NAME idcam_vcam_diag)
    if(MSVC)
        target_compile_options(idcam_vcam_diag PRIVATE /W4 /permissive- /EHsc)
    endif()

    # Backend Media Foundation (Windows 11): sumber media yang dimuat Windows Frame Server. Hanya x64 (Frame Server adalah proses 64 bit).
    # Dibangun terpisah dari idcam_vcam.dll supaya backend DirectShow tidak tersentuh.
    if(CMAKE_SIZEOF_VOID_P EQUAL 8)
        add_library(idcam_mfcam SHARED src/mf_source.cpp src/mf_dll.cpp src/slate.cpp idcam_mfcam.def)
        target_link_libraries(idcam_mfcam PRIVATE idcam_mf_core mfplat mf mfuuid ole32 oleaut32 advapi32 user32 gdi32 propsys avrt)
        target_compile_definitions(idcam_mfcam PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
        set_target_properties(idcam_mfcam PROPERTIES OUTPUT_NAME idcam_mfcam)

        # Alat pasang/lepas/status kamera virtual MF dan selftest in-proc (tanpa Frame Server).
        add_executable(idcam_mfcam_ctl tools/mfcam_ctl.cpp tools/mfcam_selftest.cpp)
        target_link_libraries(idcam_mfcam_ctl PRIVATE idcam_mf_core mfplat mf mfreadwrite mfuuid ole32 oleaut32 advapi32 user32 propsys)
        target_compile_definitions(idcam_mfcam_ctl PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
        set_target_properties(idcam_mfcam_ctl PROPERTIES OUTPUT_NAME idcam_mfcam_ctl)
        if(MSVC)
            target_compile_options(idcam_mfcam PRIVATE /W4 /permissive- /EHsc)
            target_compile_options(idcam_mfcam_ctl PRIVATE /W4 /permissive- /EHsc)
        endif()
    endif()
endif()
