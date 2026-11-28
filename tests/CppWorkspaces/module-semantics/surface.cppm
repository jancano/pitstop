export module phase.evidence:surface;

export namespace phase_api {
    template<class T>
    concept Summable = requires(T a) { a + a; };

    template<Summable T>
    T twice(T value) { return value + value; }

    enum class Tag { Sample };
}
