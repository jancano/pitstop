cmake_minimum_required(VERSION 3.28)
project(PitstopCMakeDependencies LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

find_package(LocalSettings CONFIG REQUIRED PATHS "${CMAKE_CURRENT_SOURCE_DIR}/package" NO_DEFAULT_PATH)

include(FetchContent)
FetchContent_Declare(local_math SOURCE_DIR "${CMAKE_CURRENT_SOURCE_DIR}/vendor/local_math")
FetchContent_MakeAvailable(local_math)

add_custom_command(
    OUTPUT "${CMAKE_CURRENT_BINARY_DIR}/generated.cpp"
    COMMAND "${CMAKE_COMMAND}" -E copy_if_different "${CMAKE_CURRENT_SOURCE_DIR}/generated.cpp.in" "${CMAKE_CURRENT_BINARY_DIR}/generated.cpp"
    DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/generated.cpp.in"
    VERBATIM)

add_executable(dependency_demo main.cpp "${CMAKE_CURRENT_BINARY_DIR}/generated.cpp")
target_link_libraries(dependency_demo PRIVATE LocalSettings::Settings local_math)
