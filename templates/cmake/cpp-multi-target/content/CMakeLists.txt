cmake_minimum_required(VERSION 3.28)
project({{id:projectName}} LANGUAGES CXX)

string(REGEX REPLACE "^[c+]+" "" pitstop_standard "{{standard}}")
set(CMAKE_CXX_STANDARD "${pitstop_standard}")
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_executable(app main.cpp)
add_executable(check main.cpp)
target_compile_definitions(app PRIVATE PROJECT_VALUE=42)
target_compile_definitions(check PRIVATE PROJECT_VALUE=17)

# Pitstop target membership
