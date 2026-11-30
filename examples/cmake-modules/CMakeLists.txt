cmake_minimum_required(VERSION 3.28)
project(PitstopCMakeModules LANGUAGES C CXX)

set(PITSTOP_CXX_STANDARD 23 CACHE STRING "C++ standard for the example")
set(CMAKE_CXX_STANDARD ${PITSTOP_CXX_STANDARD})
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_subdirectory(lib)

add_executable(cmake_demo main.cpp shared.cpp)
target_compile_definitions(cmake_demo PRIVATE DEMO_OFFSET=1)
target_link_libraries(cmake_demo PRIVATE arithmetic)

add_executable(cmake_alternate main.cpp shared.cpp)
target_compile_definitions(cmake_alternate PRIVATE DEMO_OFFSET=2)
target_link_libraries(cmake_alternate PRIVATE arithmetic)

# Pitstop target membership
