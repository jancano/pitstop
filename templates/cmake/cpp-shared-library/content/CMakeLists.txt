cmake_minimum_required(VERSION 3.28)
project({{id:projectName}} LANGUAGES CXX)

string(REGEX REPLACE "^[c+]+" "" pitstop_standard "{{standard}}")
set(CMAKE_CXX_STANDARD "${pitstop_standard}")
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(answer SHARED answer.cpp)
set_target_properties(answer PROPERTIES WINDOWS_EXPORT_ALL_SYMBOLS ON)
target_include_directories(answer PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}")
add_executable(app main.cpp)
target_link_libraries(app PRIVATE answer)

# Pitstop target membership
