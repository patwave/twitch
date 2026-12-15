cmake_minimum_required(VERSION 3.28...3.30)

include("${CMAKE_CURRENT_SOURCE_DIR}/cmake/common/bootstrap.cmake" NO_POLICY_SCOPE)

project(${_name} VERSION ${_version})

option(ENABLE_FRONTEND_API "Use obs-frontend-api for UI functionality" OFF)
option(ENABLE_QT "Use Qt functionality" OFF)

include(compilerconfig)
include(defaults)
include(helpers)

add_library(${CMAKE_PROJECT_NAME} MODULE)

find_package(libobs REQUIRED)
target_link_libraries(${CMAKE_PROJECT_NAME} PRIVATE OBS::libobs)

# Code partagé par les plugins Gentle Stream (OSC, serveur web, JSON) : obs/common
set(GENTLE_COMMON "${CMAKE_CURRENT_SOURCE_DIR}/../common/src")
target_sources(
  ${CMAKE_PROJECT_NAME}
  PRIVATE
    src/plugin-main.c
    src/sound-guard-filter.cpp
    src/sound-guard-core.cpp
    src/settings-io.cpp
    ${GENTLE_COMMON}/osc-sender.cpp
    ${GENTLE_COMMON}/osc-receiver.cpp
    ${GENTLE_COMMON}/web-server.cpp
)
target_include_directories(${CMAKE_PROJECT_NAME} PRIVATE ${GENTLE_COMMON})
include("${CMAKE_CURRENT_SOURCE_DIR}/../common/cmake/gentle-web.cmake")
gentle_embed_web(${CMAKE_PROJECT_NAME})
target_compile_features(${CMAKE_PROJECT_NAME} PRIVATE cxx_std_17)

if(WIN32)
  # windows.h définit sinon des macros min/max qui cassent std::min/std::max
  target_compile_definitions(${CMAKE_PROJECT_NAME} PRIVATE NOMINMAX WIN32_LEAN_AND_MEAN)
  target_link_libraries(${CMAKE_PROJECT_NAME} PRIVATE ws2_32)
endif()

set_target_properties_plugin(${CMAKE_PROJECT_NAME} PROPERTIES OUTPUT_NAME ${_name})
