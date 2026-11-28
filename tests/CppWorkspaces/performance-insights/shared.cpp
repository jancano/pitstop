int shared_cost() {
#if INSIGHTS_VALUE
    auto* number = new int(2);
    int value = *number;
    delete number;
    return value;
#else
    return 4;
#endif
}
