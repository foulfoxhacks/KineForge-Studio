# KineForge - native build (engine core, engine host, SteamVR driver, tests).
# SPDX-License-Identifier: Apache-2.0
cmake_minimum_required(VERSION 3.25)
project(KineForge VERSION 0.2.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")   # static CRT: no VC++ redist needed
set(CMAKE_POLICY_DEFAULT_CMP0135 NEW)

option(KF_BUILD_TESTS "Build unit tests" ON)
option(KF_BUILD_HOST "Build engine host and SteamVR driver" ON)

if(MSVC)
  add_compile_options(/W4 /permissive- /utf-8 /wd4324 /fp:precise)
  add_compile_definitions(_CRT_SECURE_NO_WARNINGS NOMINMAX WIN32_LEAN_AND_MEAN)
endif()

include(FetchContent)

# --- nlohmann/json (MIT)
FetchContent_Declare(json URL https://github.com/nlohmann/json/releases/download/v3.12.0/json.tar.xz)
FetchContent_MakeAvailable(json)

# --- OpenVR SDK (BSD-3-Clause): headers + import library + runtime DLL only.
set(KF_OPENVR_TAG v2.18.4)
set(KF_OPENVR_DIR ${CMAKE_BINARY_DIR}/_deps/openvr-${KF_OPENVR_TAG})
set(_ovr https://raw.githubusercontent.com/ValveSoftware/openvr/${KF_OPENVR_TAG})
foreach(f headers/openvr.h headers/openvr_driver.h lib/win64/openvr_api.lib bin/win64/openvr_api.dll LICENSE)
  if(NOT EXISTS ${KF_OPENVR_DIR}/${f})
    message(STATUS "Downloading OpenVR ${f}")
    file(DOWNLOAD ${_ovr}/${f} ${KF_OPENVR_DIR}/${f} STATUS st TLS_VERIFY ON)
    list(GET st 0 code)
    if(NOT code EQUAL 0)
      file(REMOVE ${KF_OPENVR_DIR}/${f})
      message(FATAL_ERROR "OpenVR download failed: ${f} ${st}")
    endif()
  endif()
endforeach()
add_library(openvr_api SHARED IMPORTED GLOBAL)
set_target_properties(openvr_api PROPERTIES
  IMPORTED_IMPLIB ${KF_OPENVR_DIR}/lib/win64/openvr_api.lib
  IMPORTED_LOCATION ${KF_OPENVR_DIR}/bin/win64/openvr_api.dll
  INTERFACE_INCLUDE_DIRECTORIES ${KF_OPENVR_DIR}/headers)
add_library(openvr_driver_headers INTERFACE)
target_include_directories(openvr_driver_headers INTERFACE ${KF_OPENVR_DIR}/headers)

# --- Tracking core: pure, allocation-bounded, platform-neutral.
add_library(kf_core STATIC
  engine/inverse-kinematics/ik.cpp
  engine/classification/pose_classifier.cpp
  engine/sensor-fusion/fusion.cpp
  engine/estimation/estimator.cpp
  engine/constraints/anatomy.cpp
  engine/quality/motion_quality.cpp
  engine/export/motion_export.cpp
  engine/personalization/personalization.cpp
  engine/calibration/calibration.cpp
  outputs/generic-osc/osc.cpp
  outputs/vrchat-osc/vrchat_osc.cpp
  outputs/vmc/vmc.cpp
  inputs/simulation/simulator.cpp
  inputs/camera/camera_input.cpp
  inputs/network/network_input.cpp
  engine/core/config.cpp
  engine/core/pipeline.cpp)
target_include_directories(kf_core PUBLIC ${CMAKE_SOURCE_DIR}/engine ${CMAKE_SOURCE_DIR})
target_link_libraries(kf_core PUBLIC nlohmann_json::nlohmann_json)
target_compile_definitions(kf_core PUBLIC KF_VERSION="${PROJECT_VERSION}")

# --- KineForge.Engine.exe
if(KF_BUILD_HOST)
add_executable(kf_engine_host
  apps/engine-host/main.cpp
  apps/engine-host/control_server.cpp
  apps/engine-host/motion_tools.cpp
  inputs/openvr/openvr_input.cpp)
target_link_libraries(kf_engine_host PRIVATE kf_core openvr_api ws2_32 winmm)
set_target_properties(kf_engine_host PROPERTIES OUTPUT_NAME "KineForge.Engine")
add_custom_command(TARGET kf_engine_host POST_BUILD
  COMMAND ${CMAKE_COMMAND} -E copy_if_different ${KF_OPENVR_DIR}/bin/win64/openvr_api.dll $<TARGET_FILE_DIR:kf_engine_host>)

# --- SteamVR driver: driver_kineforge.dll
add_library(driver_kineforge SHARED drivers/steamvr/src/driver_main.cpp)
set_target_properties(driver_kineforge PROPERTIES PREFIX "" OUTPUT_NAME "driver_kineforge")
target_include_directories(driver_kineforge PRIVATE ${CMAKE_SOURCE_DIR}/engine ${CMAKE_SOURCE_DIR})
target_link_libraries(driver_kineforge PRIVATE openvr_driver_headers)
endif()

if(KF_BUILD_TESTS)
  FetchContent_Declare(googletest URL https://github.com/google/googletest/archive/refs/tags/v1.18.0.zip)
  set(gtest_force_shared_crt OFF CACHE BOOL "" FORCE)
  set(INSTALL_GTEST OFF CACHE BOOL "" FORCE)
  FetchContent_MakeAvailable(googletest)
  enable_testing()
  add_executable(kf_tests
    tests/native/test_math.cpp
    tests/native/test_ik.cpp
    tests/native/test_estimation.cpp
    tests/native/test_osc.cpp
    tests/native/test_fusion_calibration.cpp
    tests/native/test_pipeline.cpp
    tests/native/test_tracking_features.cpp)
  target_link_libraries(kf_tests PRIVATE kf_core GTest::gtest_main)
  target_compile_definitions(kf_tests PRIVATE KF_SOURCE_DIR="${CMAKE_SOURCE_DIR}")
  include(GoogleTest)
  gtest_discover_tests(kf_tests DISCOVERY_MODE PRE_TEST)
endif()
