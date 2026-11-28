#include <new>
#include <utility>

using Size = decltype(sizeof(0));

struct Record {
    int value;
    explicit Record(int n = 1) : value(n) {}
    Record(const Record& other) : value(other.value) {}
    Record(Record&& other) noexcept : value(other.value) { other.value = 0; }
    Record& operator=(const Record& other) { value = other.value; return *this; }
    Record& operator=(Record&& other) noexcept { value = other.value; other.value = 0; return *this; }
    ~Record() {}
};

struct Converts { Converts(int) {} };
struct CopyOnly { CopyOnly() = default; CopyOnly(const CopyOnly&) {} };
struct Trivial { int value; };
struct Custom {
    static void* operator new(Size size) { return ::operator new(size); }
    static void operator delete(void* ptr) { ::operator delete(ptr); }
    static void* operator new(Size, int);
    static void operator delete(void*, int);
};

void* Custom::operator new(Size size, int) { return ::operator new(size); }
void Custom::operator delete(void* ptr, int) { ::operator delete(ptr); }

static Record static_object;
thread_local Record thread_object;

void value_argument(Record) {}
void reference_argument(const Record&) {}
void rvalue_argument(Record&&) {}
void converting_argument(Converts) {}

Record direct_result() { return Record(2); }
Record nrvo_result() { Record local; return local; }
Record moved_result() { Record local; return std::move(local); }
Record parameter_result(Record input) { return input; }
Record conditional_result(bool flag) { Record left(1), right(2); if (flag) return left; return right; }

int language_operations() {
    Record first;
    Record copied(first);
    Record moved(std::move(first));
    const Record constant;
    Record copied_again(std::move(constant));
    copied = constant;
    copied = std::move(moved);
    CopyOnly copy_only;
    CopyOnly still_copied(std::move(copy_only));
    Trivial trivial{1};
    Trivial trivial_copy(trivial);
    Record& alias = copied;
    Record&& cast_only = std::move(copied);
    const Record& extended = Record(3);
    value_argument(copied);
    value_argument(std::move(copied));
    value_argument(Record(4));
    reference_argument(std::move(constant));
    rvalue_argument(std::move(copied));
    converting_argument(42);
    alignas(Record) unsigned char bytes[sizeof(Record)];
    auto* placed = ::new (bytes) Record;
    placed->~Record();
    auto* allocated = new Record;
    auto* array = new int[4];
    auto* custom = new Custom;
    auto* custom_placement = new (5) Custom;
    delete allocated;
    delete[] array;
    delete custom;
    delete custom_placement;
    auto captures = [copied_again, &alias, transfer = std::move(copied)] { return copied_again.value + alias.value + transfer.value; };
    return captures() + extended.value + cast_only.value + trivial_copy.value;
}

struct Forwarded {
    Forwarded() = default;
    Forwarded(const Forwarded&) = default;
    template<class T> Forwarded(T&) {}
};
struct alignas(64) OverAligned { int value; };

namespace unrelated {
Record&& move(Record& record) { return static_cast<Record&&>(record); }
}

int negative_cases() {
    Forwarded first;
    Forwarded by_template(first);
    (void)by_template;
    (void)sizeof(new int);
    Record record;
    Record&& alias = unrelated::move(record);
    auto* aligned = new OverAligned{3};
    int result = aligned->value + alias.value;
    delete aligned;
    return result;
}
