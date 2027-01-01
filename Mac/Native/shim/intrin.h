// Stands in for the Microsoft header named by Source/Processing/Bridge.cpp.
#pragma once
static inline int _InterlockedCompareExchange(volatile int *target, int value, int comparand) noexcept {
    int expected = comparand;
    __atomic_compare_exchange_n(target, &expected, value, false, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
    return expected;
}
