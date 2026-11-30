configure_file(build_value.h.in build_value.h @ONLY)

add_library(arithmetic STATIC adjustment.c implementation.cpp)
target_sources(arithmetic PUBLIC FILE_SET CXX_MODULES FILES arithmetic.cppm values.cppm)
target_sources(arithmetic PRIVATE FILE_SET private_modules TYPE CXX_MODULES FILES detail.cppm)
set_source_files_properties("${CMAKE_CURRENT_BINARY_DIR}/build_value.h" PROPERTIES GENERATED TRUE)
target_sources(arithmetic PRIVATE "${CMAKE_CURRENT_BINARY_DIR}/build_value.h")
target_include_directories(arithmetic PRIVATE "${CMAKE_CURRENT_BINARY_DIR}")

# Pitstop target membership
