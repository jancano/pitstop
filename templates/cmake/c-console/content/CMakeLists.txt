cmake_minimum_required(VERSION 3.28)
project({{id:projectName}} LANGUAGES C)

string(REGEX REPLACE "^[c+]+" "" pitstop_standard "{{standard}}")
set(CMAKE_C_STANDARD "${pitstop_standard}")
set(CMAKE_C_STANDARD_REQUIRED ON)
set(CMAKE_C_EXTENSIONS OFF)

add_executable(app main.c)

# Pitstop target membership
