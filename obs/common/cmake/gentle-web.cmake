# Intègre la page commune (obs/common/web/index.html) au binaire de la cible, sous forme de tableau d'octets :
# pas de fichier à installer, et pas de limite de taille de chaîne (MSVC refuse les littéraux de plus de 64 Kio).
# Modifier la page relance la configuration (CMAKE_CONFIGURE_DEPENDS).
function(gentle_embed_web target)
  set(_page "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/../web/index.html")
  set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${_page}")
  file(READ "${_page}" _hex HEX)
  string(LENGTH "${_hex}" _len)
  math(EXPR _size "${_len} / 2")
  string(REGEX REPLACE "([0-9a-f][0-9a-f])" "0x\\1," _bytes "${_hex}")
  string(REGEX REPLACE "((0x[0-9a-f][0-9a-f],){32})" "\\1\n" _bytes "${_bytes}")
  set(_out "${CMAKE_CURRENT_BINARY_DIR}/gentle-web-page.cpp")
  file(
    WRITE
    "${_out}.tmp"
    "// Généré par gentle-web.cmake depuis obs/common/web/index.html : ne pas modifier.\n"
    "#include \"gentle-web.hpp\"\n"
    "namespace {\nconst unsigned char kPage[] = {\n${_bytes}0x00};\n}\n"
    "const char *gentle::web_page() { return reinterpret_cast<const char *>(kPage); }\n"
    "size_t gentle::web_page_size() { return ${_size}; }\n"
  )
  file(COPY_FILE "${_out}.tmp" "${_out}" ONLY_IF_DIFFERENT)
  target_sources(${target} PRIVATE "${_out}")
endfunction()
