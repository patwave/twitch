# ONNX Runtime (Microsoft, licence MIT), récupéré depuis le paquet NuGet officiel
# Microsoft.ML.OnnxRuntime, qui contient les bibliothèques natives macOS et Windows.

set(ORT_VERSION 1.20.1)
set(ORT_SHA256 9c32108e9a1c78b090a95c2a219f244dd5f067d4caf68fb0f967103f3f20839c)
set(ORT_URL "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/${ORT_VERSION}/microsoft.ml.onnxruntime.${ORT_VERSION}.nupkg")
set(ORT_ROOT "${CMAKE_BINARY_DIR}/_deps/onnxruntime-${ORT_VERSION}")
set(ORT_ARCHIVE "${CMAKE_BINARY_DIR}/_deps/onnxruntime-${ORT_VERSION}.nupkg")

if(NOT EXISTS "${ORT_ROOT}/.extracted")
  message(STATUS "Téléchargement d'ONNX Runtime ${ORT_VERSION} (NuGet)")
  file(DOWNLOAD "${ORT_URL}" "${ORT_ARCHIVE}" EXPECTED_HASH SHA256=${ORT_SHA256} SHOW_PROGRESS)
  file(
    ARCHIVE_EXTRACT
    INPUT "${ORT_ARCHIVE}"
    DESTINATION "${ORT_ROOT}"
    PATTERNS "build/native/include/*" "runtimes/osx-arm64/native/*" "runtimes/osx-x64/native/*" "runtimes/win-x64/native/*"
  )
  file(TOUCH "${ORT_ROOT}/.extracted")
endif()

set(ORT_INCLUDE_DIR "${ORT_ROOT}/build/native/include")

if(APPLE)
  # Bibliothèque universelle arm64 + x86_64, nommée comme son install name (@rpath/libonnxruntime.X.Y.Z.dylib)
  set(ORT_DYLIB "${ORT_ROOT}/libonnxruntime.${ORT_VERSION}.dylib")
  if(NOT EXISTS "${ORT_DYLIB}")
    execute_process(
      COMMAND
        lipo -create "${ORT_ROOT}/runtimes/osx-arm64/native/libonnxruntime.dylib"
        "${ORT_ROOT}/runtimes/osx-x64/native/libonnxruntime.dylib" -output "${ORT_DYLIB}"
      COMMAND_ERROR_IS_FATAL ANY
    )
    # lipo retire la signature : signature ad hoc, sinon la signature du bundle échoue
    # (deux execute_process séparés : plusieurs COMMAND dans un seul forment un pipeline parallèle)
    execute_process(COMMAND codesign --force --sign - "${ORT_DYLIB}" COMMAND_ERROR_IS_FATAL ANY)
  endif()
  add_library(onnxruntime SHARED IMPORTED GLOBAL)
  set_target_properties(
    onnxruntime
    PROPERTIES IMPORTED_LOCATION "${ORT_DYLIB}" INTERFACE_INCLUDE_DIRECTORIES "${ORT_INCLUDE_DIR}"
  )
elseif(WIN32)
  set(ORT_DLL "${ORT_ROOT}/runtimes/win-x64/native/onnxruntime.dll")
  add_library(onnxruntime SHARED IMPORTED GLOBAL)
  set_target_properties(
    onnxruntime
    PROPERTIES
      IMPORTED_LOCATION "${ORT_DLL}"
      IMPORTED_IMPLIB "${ORT_ROOT}/runtimes/win-x64/native/onnxruntime.lib"
      INTERFACE_INCLUDE_DIRECTORIES "${ORT_INCLUDE_DIR}"
  )
else()
  message(FATAL_ERROR "Face Props : seuls macOS et Windows sont pris en charge")
endif()
