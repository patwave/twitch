# Outils hors OBS : banc d'essai du cœur et outil d'analyse de WAV. Se construit seul :
#   cmake -S tools -B build_tools -DCMAKE_BUILD_TYPE=Release && cmake --build build_tools
cmake_minimum_required(VERSION 3.20)
project(sound-guard-tools CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(sound-guard-core STATIC ../src/sound-guard-core.cpp ../src/settings-io.cpp ../src/sound-guard-treatments.cpp)
target_include_directories(sound-guard-core PUBLIC ../src ../../common/src)

add_executable(sound-guard-test core-test.cpp)
target_link_libraries(sound-guard-test PRIVATE sound-guard-core)

add_executable(sound-guard-analyze analyze.cpp wav-io.cpp)
target_link_libraries(sound-guard-analyze PRIVATE sound-guard-core)
