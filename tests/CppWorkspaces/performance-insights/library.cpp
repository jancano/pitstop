#include <cstdlib>
#include <functional>
#include <memory>
#include <memory_resource>
#include <new>
#include <string>
#include <vector>

namespace unrelated {
void* malloc(unsigned) { return nullptr; }
struct vector { void push_back(int) {} };
}

int library_operations(const char* input) {
    auto* raw = std::malloc(64);
    raw = std::realloc(raw, 128);
    std::free(raw);
    (void)unrelated::malloc(10);
    unrelated::vector other;
    other.push_back(0);
    auto* item = new (std::nothrow) int(7);
    delete item;
    auto unique = std::make_unique<int>(1);
    auto taken = std::move(unique);
    auto shared = std::make_shared<int>(2);
    auto another = shared;
    auto moved = std::move(another);
    std::weak_ptr<int> weak = shared;
    moved.reset();
    auto allocated_shared = std::allocate_shared<int>(std::allocator<int>{}, 4);
    std::vector<int> values;
    values.reserve(4);
    values.push_back(1);
    values.emplace_back(2);
    values.shrink_to_fit();
    auto copy = values;
    auto transferred = std::move(values);
    std::string text(input);
    text.append(input);
    std::function<int()> callable = [text] { return static_cast<int>(text.size()); };
    alignas(int) unsigned char buffer[128];
    std::pmr::monotonic_buffer_resource pool(buffer, sizeof(buffer), std::pmr::null_memory_resource());
    std::pmr::vector<int> supplied(&pool);
    supplied.push_back(12);
    return callable() + *taken + *shared + *allocated_shared + copy[0] + transferred[1] + supplied[0] + weak.expired();
}
