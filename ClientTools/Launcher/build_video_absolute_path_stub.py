"""Generate the native movie reader's CreateFileW wrapper; no game access."""
import hashlib
from pathlib import Path
from build_music_absolute_path_stub import WIDE_SOURCE, assemble


def main():
    source = WIDE_SOURCE.replace(
        '.byte 0x6D,0,0x75,0,0x73,0,0x69,0,0x63,0',
        '.byte 0x76,0,0x69,0,0x64,0,0x65,0,0x6F,0')
    code = assemble(source).hex().upper()
    digest = hashlib.sha256(source.encode('utf-8')).hexdigest().upper()
    Path(__file__).with_name('VideoAbsolutePathStub.cs').write_text(
        '// Generated Win64 video wrapper assembly SHA256: ' + digest + '\n'
        + 'static class VideoAbsolutePathStub\n{\n'
        + '    public const string Code="' + code + '";\n}\n', encoding='utf-8')
    print('Generated Video CreateFileW wrapper')


if __name__ == '__main__':
    main()
