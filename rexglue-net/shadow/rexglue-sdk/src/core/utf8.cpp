/**
 ******************************************************************************
 * Xenia : Xbox 360 Emulator Research Project                                 *
 ******************************************************************************
 * Copyright 2020 Ben Vanik. All rights reserved.                             *
 * Released under the BSD license - see LICENSE in the root for more details. *
 ******************************************************************************
 *
 * @modified    Tom Clay, 2026 - Adapted for ReXGlue runtime
 */

#include <algorithm>
#include <cstdint>
#include <iterator>
#include <locale>
#include <numeric>
#include <string>
#include <string_view>
#include <tuple>
#include <vector>

#include <rex/string/utf8.h>

#define UTF_CPP_CPLUSPLUS 201703L
#include <utf8.h>

namespace utfcpp = utf8;

using citer = std::string_view::const_iterator;
using utf8_citer = utfcpp::iterator<std::string_view::const_iterator>;

namespace rex::string {

namespace {

constexpr char32_t kReplacementChar = 0xFFFDu;

inline bool IsValidUtf8(const std::string_view source) {
  return utfcpp::is_valid(source.cbegin(), source.cend());
}

inline std::string SanitizeUtf8(const std::string_view source) {
  std::string result;
  result.reserve(source.size());
  utfcpp::replace_invalid(source.cbegin(), source.cend(), std::back_inserter(result),
                          kReplacementChar);
  return result;
}

inline bool IsValidUtf16(const std::u16string_view source) {
  for (size_t i = 0; i < source.size(); ++i) {
    const uint16_t ch = static_cast<uint16_t>(source[i]);
    if (ch >= 0xD800u && ch <= 0xDBFFu) {
      if (i + 1 >= source.size()) {
        return false;
      }
      const uint16_t low = static_cast<uint16_t>(source[i + 1]);
      if (low < 0xDC00u || low > 0xDFFFu) {
        return false;
      }
      ++i;
    } else if (ch >= 0xDC00u && ch <= 0xDFFFu) {
      return false;
    }
  }
  return true;
}

inline std::u16string SanitizeUtf16(const std::u16string_view source) {
  std::u16string result;
  result.reserve(source.size());
  for (size_t i = 0; i < source.size(); ++i) {
    const char16_t ch = source[i];
    const uint16_t code = static_cast<uint16_t>(ch);
    if (code >= 0xD800u && code <= 0xDBFFu) {
      if (i + 1 < source.size()) {
        const uint16_t low = static_cast<uint16_t>(source[i + 1]);
        if (low >= 0xDC00u && low <= 0xDFFFu) {
          result.push_back(ch);
          result.push_back(source[i + 1]);
          ++i;
          continue;
        }
      }
      result.push_back(static_cast<char16_t>(kReplacementChar));
    } else if (code >= 0xDC00u && code <= 0xDFFFu) {
      result.push_back(static_cast<char16_t>(kReplacementChar));
    } else {
      result.push_back(ch);
    }
  }
  return result;
}

inline bool IsValidCodePoint(const char32_t c) {
  const uint32_t u = static_cast<uint32_t>(c);
  return u <= 0x10FFFFu && !(u >= 0xD800u && u <= 0xDFFFu);
}

inline uint8_t LowerAsciiByte(const uint8_t c) {
  return (c >= 'A' && c <= 'Z') ? static_cast<uint8_t>(c + 32) : c;
}

template <bool CaseInsensitive>
inline std::vector<std::string_view> SplitFallbackInHaystack(const std::string_view haystack,
                                                             const std::string_view needles,
                                                             const bool remove_empty) {
  // Collect valid delimiter units without ever slicing into a temporary string: all returned
  // string_views point directly into `haystack`.
  std::string clean_needles_storage;
  std::string_view clean_needles = needles;
  if (!IsValidUtf8(needles)) {
    clean_needles_storage = SanitizeUtf8(needles);
    clean_needles = clean_needles_storage;
  }

  std::vector<uint8_t> ascii_needles;
  std::vector<std::string_view> multi_needles;
  auto [nb, ne] = std::pair{
      utf8_citer(clean_needles.cbegin(), clean_needles.cbegin(), clean_needles.cend()),
      utf8_citer(clean_needles.cend(), clean_needles.cbegin(), clean_needles.cend())};
  for (auto it = nb; it != ne;) {
    auto next = std::next(it);
    const size_t start = static_cast<size_t>(std::distance(clean_needles.cbegin(), it.base()));
    const size_t len = static_cast<size_t>(std::distance(it.base(), next.base()));
    if (len == 1) {
      ascii_needles.push_back(static_cast<uint8_t>(clean_needles[start]));
    } else {
      multi_needles.push_back(clean_needles.substr(start, len));
    }
    it = next;
  }

  std::vector<std::string_view> result;
  size_t last = 0;
  for (size_t i = 0; i < haystack.size();) {
    size_t match_len = 0;
    const uint8_t ch = static_cast<uint8_t>(haystack[i]);
    for (uint8_t n : ascii_needles) {
      if (CaseInsensitive ? (LowerAsciiByte(ch) == LowerAsciiByte(n)) : (ch == n)) {
        match_len = 1;
        break;
      }
    }
    if (match_len == 0) {
      for (const std::string_view m : multi_needles) {
        if (i + m.size() <= haystack.size() && haystack.substr(i, m.size()) == m) {
          match_len = m.size();
          break;
        }
      }
    }
    if (match_len > 0) {
      if (i != last) {
        result.push_back(haystack.substr(last, i - last));
      } else if (!remove_empty) {
        result.push_back("");
      }
      i += match_len;
      last = i;
    } else {
      ++i;
    }
  }
  if (last != haystack.size()) {
    result.push_back(haystack.substr(last));
  }
  return result;
}

template <bool CaseInsensitive>
inline std::string_view::size_type FindAnyOfFallback(const std::string_view haystack,
                                                     const std::string_view needles) {
  std::string clean_needles_storage;
  std::string_view clean_needles = needles;
  if (!IsValidUtf8(needles)) {
    clean_needles_storage = SanitizeUtf8(needles);
    clean_needles = clean_needles_storage;
  }

  std::vector<uint8_t> ascii_needles;
  std::vector<std::string_view> multi_needles;
  auto nb = utf8_citer(clean_needles.cbegin(), clean_needles.cbegin(), clean_needles.cend());
  auto ne = utf8_citer(clean_needles.cend(), clean_needles.cbegin(), clean_needles.cend());
  for (auto it = nb; it != ne;) {
    auto next = std::next(it);
    const size_t start = static_cast<size_t>(std::distance(clean_needles.cbegin(), it.base()));
    const size_t len = static_cast<size_t>(std::distance(it.base(), next.base()));
    if (len == 1) {
      ascii_needles.push_back(static_cast<uint8_t>(clean_needles[start]));
    } else {
      multi_needles.push_back(clean_needles.substr(start, len));
    }
    it = next;
  }

  for (size_t i = 0; i < haystack.size(); ++i) {
    const uint8_t ch = static_cast<uint8_t>(haystack[i]);
    for (uint8_t n : ascii_needles) {
      if (CaseInsensitive ? (LowerAsciiByte(ch) == LowerAsciiByte(n)) : (ch == n)) {
        return i;
      }
    }
    for (const std::string_view m : multi_needles) {
      if (i + m.size() <= haystack.size() && haystack.substr(i, m.size()) == m) {
        return i;
      }
    }
  }
  return std::string_view::npos;
}

template <bool CaseInsensitive>
inline std::string_view::size_type FindFirstOfFallback(const std::string_view haystack,
                                                       const std::string_view needle) {
  if (needle.size() > haystack.size()) {
    return std::string_view::npos;
  }
  if constexpr (!CaseInsensitive) {
    return haystack.find(needle);
  } else {
    for (size_t i = 0; i + needle.size() <= haystack.size(); ++i) {
      bool match = true;
      for (size_t j = 0; j < needle.size(); ++j) {
        if (LowerAsciiByte(static_cast<uint8_t>(haystack[i + j])) !=
            LowerAsciiByte(static_cast<uint8_t>(needle[j]))) {
          match = false;
          break;
        }
      }
      if (match) {
        return i;
      }
    }
    return std::string_view::npos;
  }
}

}  // namespace

std::string to_utf8(const std::u16string_view source) {
  if (IsValidUtf16(source)) {
    return utfcpp::utf16to8(source);
  }
  const std::u16string clean = SanitizeUtf16(source);
  return utfcpp::utf16to8(clean);
}

std::u16string to_utf16(const std::string_view source) {
  if (IsValidUtf8(source)) {
    return utfcpp::utf8to16(source);
  }
  const std::string clean = SanitizeUtf8(source);
  return utfcpp::utf8to16(clean);
}

std::string to_string(char32_t c) {
  std::string result;
  utfcpp::append(IsValidCodePoint(c) ? c : kReplacementChar, result);
  return result;
}

uint32_t lower_ascii(const uint32_t c) {
  return c >= 'A' && c <= 'Z' ? c + 32 : c;
}

uint32_t upper_ascii(const uint32_t c) {
  return c >= 'A' && c <= 'Z' ? c + 32 : c;
}

bool equal_ascii_case(const uint32_t l, const uint32_t r) {
  return l == r || lower_ascii(l) == lower_ascii(r);
}

std::pair<utf8_citer, utf8_citer> make_citer(const std::string_view view) {
  return {utf8_citer(view.cbegin(), view.cbegin(), view.cend()),
          utf8_citer(view.cend(), view.cbegin(), view.cend())};
}

std::pair<utf8_citer, utf8_citer> make_citer(const utf8_citer begin, const utf8_citer end) {
  return {utf8_citer(begin.base(), begin.base(), end.base()),
          utf8_citer(end.base(), begin.base(), end.base())};
}

size_t byte_length(utf8_citer begin, utf8_citer end) {
  return size_t(std::distance(begin.base(), end.base()));
}

size_t utf8_count(const std::string_view view) {
  if (IsValidUtf8(view)) {
    return size_t(utfcpp::distance(view.cbegin(), view.cend()));
  }
  const std::string clean = SanitizeUtf8(view);
  return size_t(utfcpp::distance(clean.cbegin(), clean.cend()));
}

std::string utf8_lower_ascii(const std::string_view view) {
  std::string storage;
  std::string_view safe = view;
  if (!IsValidUtf8(view)) {
    storage = SanitizeUtf8(view);
    safe = storage;
  }
  auto [begin, end] = make_citer(safe);
  std::string result;
  for (auto it = begin; it != end; ++it) {
    utfcpp::append(char32_t(lower_ascii(*it)), result);
  }
  return result;
}

std::string utf8_upper_ascii(const std::string_view view) {
  std::string storage;
  std::string_view safe = view;
  if (!IsValidUtf8(view)) {
    storage = SanitizeUtf8(view);
    safe = storage;
  }
  auto [begin, end] = make_citer(safe);
  std::string result;
  for (auto it = begin; it != end; ++it) {
    utfcpp::append(char32_t(upper_ascii(*it)), result);
  }
  return result;
}

template <bool LOWER>
inline size_t hash_fnv1a(const std::string_view view) {
  std::string storage;
  std::string_view safe = view;
  if (!IsValidUtf8(view)) {
    storage = SanitizeUtf8(view);
    safe = storage;
  }
  const size_t offset_basis = 0xCBF29CE484222325ull;
  const size_t prime = 0x00000100000001B3ull;
  auto work = [&prime](size_t hash, uint8_t byte_of_data) {
    hash ^= byte_of_data;
    hash *= prime;
    return hash;
  };
  auto hash = offset_basis;
  auto [begin, end] = make_citer(safe);
  for (auto it = begin; it != end; ++it) {
    uint32_t c;
    if constexpr (LOWER) {
      c = lower_ascii(*it);
    } else {
      c = *it;
    }
    hash = work(hash, uint8_t((c >> 0) & 0xFF));
    hash = work(hash, uint8_t((c >> 8) & 0xFF));
    hash = work(hash, uint8_t((c >> 16) & 0xFF));
    hash = work(hash, uint8_t((c >> 24) & 0xFF));
  }
  return hash;
}

size_t utf8_hash_fnv1a(const std::string_view view) {
  return hash_fnv1a<false>(view);
}

size_t utf8_hash_fnv1a_case(const std::string_view view) {
  return hash_fnv1a<true>(view);
}

// TODO(gibbed): this is a separate inline function instead of inline within
// split due to a Clang bug: reference to local binding 'needle_begin' declared
// in enclosing function 'split'.
inline utf8_citer find_needle(utf8_citer haystack_it, utf8_citer haystack_end,
                              utf8_citer needle_begin, utf8_citer needle_end) {
  return std::find_if(haystack_it, haystack_end, [&](const auto& c) {
    for (auto needle = needle_begin; needle != needle_end; ++needle) {
      if (c == *needle) {
        return true;
      }
    }
    return false;
  });
}

inline utf8_citer find_needle_case(utf8_citer haystack_it, utf8_citer haystack_end,
                                   utf8_citer needle_begin, utf8_citer needle_end) {
  return std::find_if(haystack_it, haystack_end, [&](const auto& c) {
    for (auto needle = needle_begin; needle != needle_end; ++needle) {
      if (equal_ascii_case(c, *needle)) {
        return true;
      }
    }
    return false;
  });
}

std::vector<std::string_view> utf8_split(const std::string_view haystack,
                                         const std::string_view needles, bool remove_empty) {
  if (!IsValidUtf8(haystack) || !IsValidUtf8(needles)) {
    return SplitFallbackInHaystack<false>(haystack, needles, remove_empty);
  }

  std::vector<std::string_view> result;

  auto [haystack_begin, haystack_end] = make_citer(haystack);
  auto [needle_begin, needle_end] = make_citer(needles);

  auto it = haystack_begin;
  auto last = it;
  for (;;) {
    it = find_needle(it, haystack_end, needle_begin, needle_end);
    if (it == haystack_end) {
      break;
    }

    if (it != last) {
      auto offset = byte_length(haystack_begin, last);
      auto length = byte_length(haystack_begin, it) - offset;
      result.push_back(haystack.substr(offset, length));
    } else if (!remove_empty) {
      result.push_back("");
    }

    ++it;
    last = it;
  }

  if (last != haystack_end) {
    auto offset = byte_length(haystack_begin, last);
    result.push_back(haystack.substr(offset));
  }

  return result;
}

bool utf8_equal_z(const std::string_view left, const std::string_view right) {
  if (!left.size()) {
    return !right.size();
  } else if (!right.size()) {
    return false;
  }
  std::string left_storage;
  std::string right_storage;
  std::string_view safe_left = left;
  std::string_view safe_right = right;
  if (!IsValidUtf8(left)) {
    left_storage = SanitizeUtf8(left);
    safe_left = left_storage;
  }
  if (!IsValidUtf8(right)) {
    right_storage = SanitizeUtf8(right);
    safe_right = right_storage;
  }
  auto [left_begin, left_end] = make_citer(safe_left);
  auto [right_begin, right_end] = make_citer(safe_right);
  auto left_it = left_begin;
  auto right_it = right_begin;
  for (; left_it != left_end && *left_it != 0 && right_it != right_end && *right_it != 0;
       ++left_it, ++right_it) {
    if (*left_it != *right_it) {
      return false;
    }
  }
  return (left_it == left_end || *left_it == 0) && (right_it == right_end || *right_it == 0);
}

bool utf8_equal_case(const std::string_view left, const std::string_view right) {
  if (!left.size()) {
    return !right.size();
  } else if (!right.size()) {
    return false;
  }
  std::string left_storage;
  std::string right_storage;
  std::string_view safe_left = left;
  std::string_view safe_right = right;
  if (!IsValidUtf8(left)) {
    left_storage = SanitizeUtf8(left);
    safe_left = left_storage;
  }
  if (!IsValidUtf8(right)) {
    right_storage = SanitizeUtf8(right);
    safe_right = right_storage;
  }
  auto [left_begin, left_end] = make_citer(safe_left);
  auto [right_begin, right_end] = make_citer(safe_right);
  return std::equal(left_begin, left_end, right_begin, right_end, equal_ascii_case);
}

bool utf8_equal_case_z(const std::string_view left, const std::string_view right) {
  if (!left.size()) {
    return !right.size();
  } else if (!right.size()) {
    return false;
  }
  std::string left_storage;
  std::string right_storage;
  std::string_view safe_left = left;
  std::string_view safe_right = right;
  if (!IsValidUtf8(left)) {
    left_storage = SanitizeUtf8(left);
    safe_left = left_storage;
  }
  if (!IsValidUtf8(right)) {
    right_storage = SanitizeUtf8(right);
    safe_right = right_storage;
  }
  auto [left_begin, left_end] = make_citer(safe_left);
  auto [right_begin, right_end] = make_citer(safe_right);
  auto left_it = left_begin;
  auto right_it = right_begin;
  for (; left_it != left_end && *left_it != 0 && right_it != right_end && *right_it != 0;
       ++left_it, ++right_it) {
    if (!equal_ascii_case(*left_it, *right_it)) {
      return false;
    }
  }
  return (left_it == left_end || *left_it == 0) && (right_it == right_end || *right_it == 0);
}

std::string_view::size_type utf8_find_any_of(const std::string_view haystack,
                                             const std::string_view needles) {
  if (needles.empty()) {
    return std::string_view::size_type(0);
  } else if (haystack.empty()) {
    return std::string_view::npos;
  }
  if (!IsValidUtf8(haystack) || !IsValidUtf8(needles)) {
    return FindAnyOfFallback<false>(haystack, needles);
  }

  auto [haystack_begin, haystack_end] = make_citer(haystack);
  auto [needle_begin, needle_end] = make_citer(needles);

  auto it = find_needle(haystack_begin, haystack_end, needle_begin, needle_end);
  if (it == haystack_end) {
    return std::string_view::npos;
  }

  return std::string_view::size_type(byte_length(haystack_begin, it));
}

std::string_view::size_type utf8_find_any_of_case(const std::string_view haystack,
                                                  const std::string_view needles) {
  if (needles.empty()) {
    return std::string_view::size_type(0);
  } else if (haystack.empty()) {
    return std::string_view::npos;
  }
  if (!IsValidUtf8(haystack) || !IsValidUtf8(needles)) {
    return FindAnyOfFallback<true>(haystack, needles);
  }

  auto [haystack_begin, haystack_end] = make_citer(haystack);
  auto [needle_begin, needle_end] = make_citer(needles);

  auto it = find_needle_case(haystack_begin, haystack_end, needle_begin, needle_end);
  if (it == haystack_end) {
    return std::string_view::npos;
  }

  return std::string_view::size_type(byte_length(haystack_begin, it));
}

std::string_view::size_type utf8_find_first_of(const std::string_view haystack,
                                               const std::string_view needle) {
  if (needle.empty()) {
    return std::string_view::size_type(0);
  } else if (haystack.empty()) {
    return std::string_view::npos;
  }
  if (!IsValidUtf8(haystack) || !IsValidUtf8(needle)) {
    return FindFirstOfFallback<false>(haystack, needle);
  }

  auto [haystack_begin, haystack_end] = make_citer(haystack);
  auto [needle_begin, needle_end] = make_citer(needle);
  auto needle_count = utf8_count(needle);

  auto it = haystack_begin;
  for (; it != haystack_end; ++it) {
    it = std::find(it, haystack_end, *needle_begin);
    if (it == haystack_end) {
      return std::string_view::npos;
    }

    auto end = it;
    for (size_t i = 0; i < needle_count; ++i) {
      if (end == haystack_end) {
        // not enough room in target for search
        return std::string_view::npos;
      }
      ++end;
    }

    auto [sub_start, sub_end] = make_citer(it, end);
    if (std::equal(needle_begin, needle_end, sub_start, sub_end)) {
      return std::string_view::size_type(byte_length(haystack_begin, it));
    }
  }

  return std::string_view::npos;
}

std::string_view::size_type utf8_find_first_of_case(const std::string_view haystack,
                                                    const std::string_view needle) {
  if (needle.empty()) {
    return std::string_view::size_type(0);
  } else if (haystack.empty()) {
    return std::string_view::npos;
  }
  if (!IsValidUtf8(haystack) || !IsValidUtf8(needle)) {
    return FindFirstOfFallback<true>(haystack, needle);
  }

  auto [haystack_begin, haystack_end] = make_citer(haystack);
  auto [needle_begin, needle_end] = make_citer(needle);
  auto needle_count = utf8_count(needle);
  auto nc = *needle_begin;

  auto it = haystack_begin;
  for (; it != haystack_end; ++it) {
    it = std::find_if(it, haystack_end,
                      [&nc](const uint32_t& c) { return equal_ascii_case(nc, c); });
    if (it == haystack_end) {
      return std::string_view::npos;
    }

    auto end = it;
    for (size_t i = 0; i < needle_count; ++i) {
      if (end == haystack_end) {
        // not enough room in target for search
        return std::string_view::npos;
      }
      ++end;
    }

    auto [sub_start, sub_end] = make_citer(it, end);
    if (std::equal(needle_begin, needle_end, sub_start, sub_end, equal_ascii_case)) {
      return std::string_view::size_type(byte_length(haystack_begin, it));
    }
  }

  return std::string_view::npos;
}

bool utf8_starts_with(const std::string_view haystack, char32_t needle) {
  if (haystack.empty()) {
    return false;
  }
  std::string storage;
  std::string_view safe_haystack = haystack;
  if (!IsValidUtf8(haystack)) {
    storage = SanitizeUtf8(haystack);
    safe_haystack = storage;
  }
  if (safe_haystack.empty()) {
    return false;
  }
  auto [it, end] = make_citer(safe_haystack);
  return *it == uint32_t(needle);
}

bool utf8_starts_with(const std::string_view haystack, const std::string_view needle) {
  if (needle.empty()) {
    return true;
  } else if (haystack.empty()) {
    return false;
  }

  std::string haystack_storage;
  std::string needle_storage;
  std::string_view safe_haystack = haystack;
  std::string_view safe_needle = needle;
  if (!IsValidUtf8(haystack)) {
    haystack_storage = SanitizeUtf8(haystack);
    safe_haystack = haystack_storage;
  }
  if (!IsValidUtf8(needle)) {
    needle_storage = SanitizeUtf8(needle);
    safe_needle = needle_storage;
  }

  auto [haystack_begin, haystack_end] = make_citer(safe_haystack);
  auto [needle_begin, needle_end] = make_citer(safe_needle);
  auto needle_count = utf8_count(safe_needle);

  auto it = haystack_begin;
  auto end = it;
  for (size_t i = 0; i < needle_count; ++i) {
    if (end == haystack_end) {
      // not enough room in target for search
      return false;
    }
    ++end;
  }

  auto [sub_start, sub_end] = make_citer(it, end);
  return std::equal(needle_begin, needle_end, sub_start, sub_end);
}

bool utf8_starts_with_case(const std::string_view haystack, const std::string_view needle) {
  if (needle.empty()) {
    return true;
  } else if (haystack.empty()) {
    return false;
  }

  std::string haystack_storage;
  std::string needle_storage;
  std::string_view safe_haystack = haystack;
  std::string_view safe_needle = needle;
  if (!IsValidUtf8(haystack)) {
    haystack_storage = SanitizeUtf8(haystack);
    safe_haystack = haystack_storage;
  }
  if (!IsValidUtf8(needle)) {
    needle_storage = SanitizeUtf8(needle);
    safe_needle = needle_storage;
  }

  auto [haystack_begin, haystack_end] = make_citer(safe_haystack);
  auto [needle_begin, needle_end] = make_citer(safe_needle);
  auto needle_count = utf8_count(safe_needle);

  auto it = haystack_begin;
  auto end = it;
  for (size_t i = 0; i < needle_count; ++i) {
    if (end == haystack_end) {
      // not enough room in target for search
      return false;
    }
    ++end;
  }

  auto [sub_start, sub_end] = make_citer(it, end);
  return std::equal(needle_begin, needle_end, sub_start, sub_end, equal_ascii_case);
}

bool utf8_ends_with(const std::string_view haystack, const std::string_view needle) {
  if (needle.empty()) {
    return true;
  } else if (haystack.empty()) {
    return false;
  }

  std::string haystack_storage;
  std::string needle_storage;
  std::string_view safe_haystack = haystack;
  std::string_view safe_needle = needle;
  if (!IsValidUtf8(haystack)) {
    haystack_storage = SanitizeUtf8(haystack);
    safe_haystack = haystack_storage;
  }
  if (!IsValidUtf8(needle)) {
    needle_storage = SanitizeUtf8(needle);
    safe_needle = needle_storage;
  }

  auto [haystack_begin, haystack_end] = make_citer(safe_haystack);
  auto [needle_begin, needle_end] = make_citer(safe_needle);
  auto needle_count = utf8_count(safe_needle);

  auto it = haystack_end;
  auto end = it;
  --it;

  for (size_t i = 1; i < needle_count; ++i) {
    if (it == haystack_begin) {
      // not enough room in target for search
      return false;
    }
    --it;
  }

  auto [sub_start, sub_end] = make_citer(it, end);
  return std::equal(needle_begin, needle_end, sub_start, sub_end);
}

bool utf8_ends_with_case(const std::string_view haystack, const std::string_view needle) {
  if (needle.empty()) {
    return true;
  } else if (haystack.empty()) {
    return false;
  }

  std::string haystack_storage;
  std::string needle_storage;
  std::string_view safe_haystack = haystack;
  std::string_view safe_needle = needle;
  if (!IsValidUtf8(haystack)) {
    haystack_storage = SanitizeUtf8(haystack);
    safe_haystack = haystack_storage;
  }
  if (!IsValidUtf8(needle)) {
    needle_storage = SanitizeUtf8(needle);
    safe_needle = needle_storage;
  }

  auto [haystack_begin, haystack_end] = make_citer(safe_haystack);
  auto [needle_begin, needle_end] = make_citer(safe_needle);
  auto needle_count = utf8_count(safe_needle);

  auto it = haystack_end;
  auto end = it;
  --it;

  for (size_t i = 0; i < needle_count; ++i) {
    if (it == haystack_begin) {
      // not enough room in target for search
      return false;
    }
    --it;
  }

  auto [sub_start, sub_end] = make_citer(it, end);
  return std::equal(needle_begin, needle_end, sub_start, sub_end, equal_ascii_case);
}

std::vector<std::string_view> utf8_split_path(const std::string_view path) {
  return utf8_split(path, "\\/", true);
}

std::string utf8_join_paths(const std::string_view left_path, const std::string_view right_path,
                            char32_t separator) {
  if (!left_path.length()) {
    return std::string(right_path);
  } else if (!right_path.length()) {
    return std::string(left_path);
  }

  std::string left_storage;
  std::string_view safe_left = left_path;
  if (!IsValidUtf8(left_path)) {
    left_storage = SanitizeUtf8(left_path);
    safe_left = left_storage;
  }
  utf8_citer it;
  std::tie(std::ignore, it) = make_citer(safe_left);
  --it;

  std::string result = std::string(left_path);
  if (*it != static_cast<uint32_t>(separator)) {
    utfcpp::append(IsValidCodePoint(separator) ? separator : kReplacementChar, result);
  }
  return result + std::string(right_path);
}

std::string utf8_join_paths(const std::vector<std::string>& paths, char32_t separator) {
  std::string result;
  auto it = paths.cbegin();
  if (it != paths.cend()) {
    result = *it++;
    for (; it != paths.cend(); ++it) {
      result = utf8_join_paths(result, *it, separator);
    }
  }
  return result;
}

std::string utf8_join_paths(const std::vector<std::string_view>& paths, char32_t separator) {
  std::string result;
  auto it = paths.cbegin();
  if (it != paths.cend()) {
    result = *it++;
    for (; it != paths.cend(); ++it) {
      result = utf8_join_paths(result, *it, separator);
    }
  }
  return result;
}

std::string utf8_fix_path_separators(const std::string_view path, char32_t new_separator) {
  if (path.empty()) {
    return std::string();
  }

  std::string storage;
  std::string_view safe_path = path;
  if (!IsValidUtf8(path)) {
    storage = SanitizeUtf8(path);
    safe_path = storage;
  }

  // Swap all separators to new_sep.
  const char32_t safe_new_sep = IsValidCodePoint(new_separator) ? new_separator : kReplacementChar;
  const char32_t old_separator = safe_new_sep == U'\\' ? U'/' : U'\\';

  auto [path_begin, path_end] = make_citer(safe_path);

  std::string result;
  auto it = path_begin;
  auto last = it;

  auto is_separator = [old_separator, safe_new_sep](char32_t c) {
    return c == uint32_t(old_separator) || c == uint32_t(safe_new_sep);
  };

  // Begins with a separator
  if (is_separator(*it)) {
    utfcpp::append(safe_new_sep, result);
    ++it;
    last = it;
  }

  for (;;) {
    it = std::find_if(it, path_end, is_separator);
    if (it == path_end) {
      break;
    }

    if (it != last) {
      auto offset = byte_length(path_begin, last);
      auto length = byte_length(path_begin, it) - offset;
      result += safe_path.substr(offset, length);
      utfcpp::append(safe_new_sep, result);
    }

    ++it;
    last = it;
  }

  if (last == path_begin) {
    return std::string(safe_path);
  }

  if (last != path_end) {
    auto offset = byte_length(path_begin, last);
    result += safe_path.substr(offset);
  }

  return result;
}

std::string utf8_find_name_from_path(const std::string_view path, char32_t separator) {
  if (path.empty()) {
    return std::string();
  }

  std::string storage;
  std::string_view safe_path = path;
  if (!IsValidUtf8(path)) {
    storage = SanitizeUtf8(path);
    safe_path = storage;
  }

  auto [begin, end] = make_citer(safe_path);

  auto it = end;
  --it;

  // skip trailing separators at the end of the path
  while (*it == uint32_t(separator)) {
    if (it == begin) {
      // path is all separators, name is empty
      return std::string();
    }
    --it;
  }

  // update end so it is before any trailing separators
  end = std::next(it);

  // skip non-separators
  while (*it != uint32_t(separator)) {
    if (it == begin) {
      break;
    }
    --it;
  }

  // if the iterator is on a separator, advance
  if (*it == uint32_t(separator)) {
    ++it;
  }

  auto offset = byte_length(begin, it);
  auto length = byte_length(it, end);
  return std::string(safe_path.substr(offset, length));
}

std::string utf8_find_base_name_from_path(const std::string_view path, char32_t separator) {
  auto name = utf8_find_name_from_path(path, separator);
  if (!name.length()) {
    return std::string();
  }

  auto [begin, end] = make_citer(name);

  auto it = end;
  --it;

  while (it != begin) {
    if (*it == uint32_t('.')) {
      break;
    }
    --it;
  }

  if (it == begin) {
    return name;
  }

  auto length = byte_length(it, end);
  auto offset = name.length() - length;
  return std::string(name.substr(0, offset));
}

std::string utf8_find_base_path(const std::string_view path, char32_t separator) {
  if (path.empty()) {
    return std::string();
  }

  std::string storage;
  std::string_view safe_path = path;
  if (!IsValidUtf8(path)) {
    storage = SanitizeUtf8(path);
    safe_path = storage;
  }

  auto [begin, end] = make_citer(safe_path);

  auto it = end;
  --it;

  // skip trailing separators at the end of the path
  while (*it == uint32_t(separator)) {
    if (it == begin) {
      return std::string();
    }
    --it;
  }

  // skip non-separators
  while (*it != uint32_t(separator)) {
    if (it == begin) {
      // there are no separators, base path is empty
      return std::string();
    }
    --it;
  }

  // Save position of the separator we just found
  auto sep_pos = it;

  // skip trailing separators at the end of the base path
  while (*it == uint32_t(separator)) {
    if (it == begin) {
      // base path is all separators, base path is empty
      return std::string();
    }
    --it;
  }

  // If we stopped at a colon (drive letter like "D:"), include the root separator
  // This ensures "D:\file.txt" returns "D:\" not "D:"
  if (*it == uint32_t(':')) {
    auto length = byte_length(begin, std::next(sep_pos));
    return std::string(safe_path.substr(0, length));
  }

  auto length = byte_length(begin, std::next(it));
  return std::string(safe_path.substr(0, length));
}

std::string utf8_canonicalize_path(const std::string_view path, char32_t separator) {
  if (path.empty()) {
    return std::string();
  }

  auto is_rooted = utf8_starts_with(path, separator);

  auto parts = utf8_split_path(path);
  for (auto it = parts.begin(); it != parts.end();) {
    const auto& part = *it;
    if (part == ".") {
      // Potential marker for current directory.
      it = parts.erase(it);
    } else if (part == "..") {
      // Ensure we don't override the device name.
      if (it != parts.begin()) {
        auto prev = std::prev(it);
        if (!utf8_ends_with(*prev, ":")) {
          it = parts.erase(prev);
        }
      }
      it = parts.erase(it);
    } else {
      ++it;
    }
  }

  return !is_rooted ? utf8_join_paths(parts, separator)
                    : to_string(separator) + utf8_join_paths(parts, separator);
}

}  // namespace rex::string
