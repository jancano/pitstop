#include <cstdio>

int package_value();
int generated_value();

int main() {
    const auto result = LOCAL_SETTINGS_VALUE + package_value() + generated_value();
    std::printf("Local dependencies: %d\n", result);
    return result == 42 ? 0 : 1;
}
