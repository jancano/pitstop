cmake_minimum_required(VERSION 4.3)

# CMake 4.3.1's opt-in. Use this example with the verified LLVM-MinGW libc++ toolchain.
set(CMAKE_EXPERIMENTAL_CXX_IMPORT_STD "451f2fe2-a8a2-47c3-bc32-94786d8fc91b")
project(PitstopCMakeStd LANGUAGES CXX)

set(PITSTOP_SAMPLE_STANDARD 23 CACHE STRING "Language standard for the standard-module sample")
if(NOT PITSTOP_SAMPLE_STANDARD IN_LIST CMAKE_CXX_COMPILER_IMPORT_STD)
    message(FATAL_ERROR "The active toolchain does not supply standard-library modules for this sample.")
endif()
set(CMAKE_CXX_STANDARD ${PITSTOP_SAMPLE_STANDARD})
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_MODULE_STD ON)

add_executable(library_demo main.cpp)
add_executable(import_completion completion.cpp)
add_executable(traditional traditional.cpp)
set_property(TARGET traditional PROPERTY CXX_MODULE_STD OFF)
