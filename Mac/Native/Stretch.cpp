// macOS build of the unmodified Windows DSP adapter, Source/Processing/Bridge.cpp.
// There is one DSP source. This file supplies the three Microsoft spellings it uses:
//   <intrin.h> and _InterlockedCompareExchange    shim/intrin.h
//   __declspec(dllexport) and __cdecl             below
//   `long` as a 32-bit cancellation cell          below
// Bridge.cpp uses `long` only for that cell and asserts that it is four bytes.
// macOS is LP64, so the cell is spelled `int`. Every standard and vendor header
// is included first and keeps its own `long`.
#include <algorithm>
#include <array>
#include <cmath>
#include <complex>
#include <cstdint>
#include <functional>
#include <limits>
#include <memory>
#include <new>
#include <random>
#include <type_traits>
#include <vector>
#include <signalsmith-stretch.h>
#include <intrin.h>

#if !defined(_WIN32)
#define __declspec(kind) __attribute__((visibility("default")))
#define __cdecl
#endif
#define long int
#include "../../Source/Processing/Bridge.cpp"
#undef long
