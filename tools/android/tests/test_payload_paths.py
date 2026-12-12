"""The Android payload uses UTF-8 root paths with char8_t disabled."""
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[3]


@unittest.skipUnless(shutil.which('clang++'), 'requires clang++')
class PayloadPathTests(unittest.TestCase):
    def test_installed_language_under_utf8_root(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp) / 'Jeu été'
            folder = root / 'data/language'
            (folder / 'en-uk').mkdir(parents=True)
            (folder / 'cultures.txt').write_text('en-uk,English\n', encoding='utf-8')
            source = Path(tmp) / 'cultures.cpp'
            source.write_text(r'''
#include "core/installed_cultures.h"
#include <cstring>

const char* game_root;
extern "C" size_t refii_bridge_rex_game_data_root(char* out, size_t capacity) {
  size_t size = std::strlen(game_root);
  if (out && capacity > size) std::memcpy(out, game_root, size + 1);
  return size;
}

int main(int, char** argv) {
  game_root = "";
  if (!refii::vfs::InstalledLanguageCultures().empty()) return 1;
  game_root = argv[1];
  return refii::vfs::InstalledLanguageCultures() == std::vector<std::string>{"en-uk"} ? 0 : 2;
}
''', encoding='utf-8')
            exe = Path(tmp) / 'cultures'
            for flag in ('-fno-char8_t', '-fchar8_t'):
                with self.subTest(flag=flag):
                    subprocess.run(['clang++', '-std=c++20', flag, '-I', ROOT / 'src/runtime/include',
                                    '-I', ROOT / 'Fable2/src/vfs/include', source, '-o', exe], check=True)
                    subprocess.run([exe, root], check=True)
