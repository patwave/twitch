# Outils hors OBS : analyse d'une vidéo par le détecteur de Flash Guard. Se construit seul :
#   cmake -S tools -B build_tools -DCMAKE_BUILD_TYPE=Release && cmake --build build_tools
cmake_minimum_required(VERSION 3.20)
project(flash-guard-tools CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_executable(flash-guard-analyze analyze.cpp ../src/flash-detector.cpp)
target_include_directories(flash-guard-analyze PRIVATE ../src)

add_executable(flash-guard-mitigate mitigate.cpp ../src/flash-detector.cpp)
target_include_directories(flash-guard-mitigate PRIVATE ../src)
