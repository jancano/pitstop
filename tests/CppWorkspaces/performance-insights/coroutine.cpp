#include <coroutine>

struct Task {
    struct promise_type;
    using Handle = std::coroutine_handle<promise_type>;
    struct promise_type {
        Task get_return_object() { return {Handle::from_promise(*this)}; }
        std::suspend_always initial_suspend() noexcept { return {}; }
        std::suspend_always final_suspend() noexcept { return {}; }
        void return_void() {}
        void unhandled_exception() {}
    };
    Handle frame;
};

Task make_task() { co_return; }

void run_task() {
    Task task = make_task();
    task.frame.resume();
    task.frame.destroy();
}
