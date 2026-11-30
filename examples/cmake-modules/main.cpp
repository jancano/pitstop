#include <cstdio>

import demo.arithmetic;

int target_offset();

int main() {
    int value = answer() + target_offset();
    std::printf("CMake demo: %d\n", value);
    return answer() == 42 && base_value() == 40 ? 0 : 1;
}
