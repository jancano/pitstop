import std;
import std.compat;

int main() {
    std::vector<int> numbers{1, 2, 3};
    ::puts("CMake standard-library modules");
    return numbers.size() == 3 ? 0 : 1;
}
