int target_offset() {
    return DEMO_OFFSET;
}

int* allocating_example() {
    return new int(DEMO_OFFSET);
}

int* nullable_example() {
    return 0;
}
