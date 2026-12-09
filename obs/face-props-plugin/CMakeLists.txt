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

if(ENABLE_FRONTEND_API)
  find_package(obs-frontend-api REQUIRED)
  target_link_libraries(${CMAKE_PROJECT_NAME} PRIVATE OBS::obs-frontend-api)
endif()

if(ENABLE_QT)
  find_package(Qt6 COMPONENTS Widgets Core)
  target_link_libraries(${CMAKE_PROJECT_NAME} PRIVATE Qt6::Core Qt6::Widgets)
  target_compile_options(
    ${CMAKE_PROJECT_NAME}
    PRIVATE $<$<C_COMPILER_ID:Clang,AppleClang>:-Wno-quoted-include-in-framework-header -Wno-comma>
  )
  set_target_properties(
    ${CMAKE_PROJECT_NAME}
    PROPERTIES AUTOMOC ON AUTOUIC ON AUTORCC ON
  )
endif()

include(cmake/onnxruntime.cmake)

target_sources(${CMAKE_PROJECT_NAME} PRIVATE src/plugin-main.c src/face-props-filter.cpp src/yunet.cpp)
target_compile_features(${CMAKE_PROJECT_NAME} PRIVATE cxx_std_17)
target_link_libraries(${CMAKE_PROJECT_NAME} PRIVATE onnxruntime)

if(APPLE)
  # ONNX Runtime est embarqué dans Contents/Frameworks du bundle .plugin. Copie en post-build (avant la
  # signature du bundle) : copiée comme ressource, Xcode la passerait à strip et casserait sa signature.
  add_custom_command(
    TARGET ${CMAKE_PROJECT_NAME}
    POST_BUILD
    COMMAND "${CMAKE_COMMAND}" -E make_directory "$<TARGET_BUNDLE_CONTENT_DIR:${CMAKE_PROJECT_NAME}>/Frameworks"
    COMMAND "${CMAKE_COMMAND}" -E copy_if_different "${ORT_DYLIB}" "$<TARGET_BUNDLE_CONTENT_DIR:${CMAKE_PROJECT_NAME}>/Frameworks/"
    VERBATIM
  )
  set_target_properties(
    ${CMAKE_PROJECT_NAME}
    PROPERTIES XCODE_ATTRIBUTE_LD_RUNPATH_SEARCH_PATHS "@loader_path/../Frameworks"
  )
elseif(WIN32)
  # windows.h définit sinon des macros min/max qui cassent std::min/std::max
  target_compile_definitions(${CMAKE_PROJECT_NAME} PRIVATE NOMINMAX)
  # onnxruntime.dll est chargée en différé depuis le dossier du plugin (voir yunet.cpp)
  target_link_options(${CMAKE_PROJECT_NAME} PRIVATE /DELAYLOAD:onnxruntime.dll)
  target_link_libraries(${CMAKE_PROJECT_NAME} PRIVATE delayimp)
  install(FILES "${ORT_DLL}" DESTINATION "${CMAKE_PROJECT_NAME}/bin/64bit")
  add_custom_command(
    TARGET ${CMAKE_PROJECT_NAME}
    POST_BUILD
    # make_directory d'abord : cette commande passe avant celle de helpers.cmake, et copier vers un
    # dossier inexistant crée un FICHIER rundir/<config>, ce qui fait échouer la suite.
    COMMAND "${CMAKE_COMMAND}" -E make_directory "${CMAKE_CURRENT_BINARY_DIR}/rundir/$<CONFIG>"
    COMMAND "${CMAKE_COMMAND}" -E copy_if_different "${ORT_DLL}" "${CMAKE_CURRENT_BINARY_DIR}/rundir/$<CONFIG>/"
    VERBATIM
  )
endif()

set_target_properties_plugin(${CMAKE_PROJECT_NAME} PROPERTIES OUTPUT_NAME ${_name})
