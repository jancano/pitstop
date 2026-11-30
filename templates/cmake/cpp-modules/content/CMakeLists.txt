cmake_minimum_required(VERSION 3.28)
project({{id:projectName}} LANGUAGES CXX)

string(REGEX REPLACE "^[c+]+" "" pitstop_standard "{{standard}}")
set(CMAKE_CXX_STANDARD "${pitstop_standard}")
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_executable(app main.cpp)
target_sources(app PRIVATE FILE_SET CXX_MODULES FILES answer.cppm)

# Pitstop target membership
