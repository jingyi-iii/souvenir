"""Emit synthetic tagged audio files to exercise the C# TagReader."""

import os
import struct

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fixtures")
PNG = bytes.fromhex(
    "89504E470D0A1A0A0000000D49484452000000010000000108060000001F15C4"
    "890000000A49444154789C6360000002000100FFFF03000006000557BFABD400"
    "00000049454E44AE426082"
)

TITLE = "测试曲目"
ARTIST = "测试歌手"
ALBUM = "测试专辑"
LYRICS = "[00:01.00]第一行\n[00:05.50]第二行\n[00:09.00]第三行"


def syncsafe(v):
    return bytes([(v >> 21) & 0x7F, (v >> 14) & 0x7F, (v >> 7) & 0x7F, v & 0x7F])


def id3_frame(fid, data):
    return fid.encode() + struct.pack(">I", len(data)) + b"\x00\x00" + data


def id3_text(fid, text):
    return id3_frame(fid, b"\x01" + text.encode("utf-16"))


def id3_tag():
    frames = b"".join([
        id3_text("TIT2", TITLE),
        id3_text("TPE1", ARTIST),
        id3_text("TALB", ALBUM),
        id3_frame("APIC", b"\x01image/png\x00\x03\xff\xfe\x00\x00" + PNG),
        id3_frame("USLT", b"\x01chi\xff\xfe\x00\x00" + LYRICS.encode("utf-16")),
    ])
    return b"ID3\x03\x00\x00" + syncsafe(len(frames)) + frames


def write_mp3():
    with open(os.path.join(OUT, "test.mp3"), "wb") as fh:
        fh.write(id3_tag())
        fh.write(b"\xff\xfb\x90\x00" * 512)


def flac_block(block_type, payload, last=False):
    header = bytes([(0x80 if last else 0x00) | block_type])
    return header + len(payload).to_bytes(3, "big") + payload


def vorbis_comment():
    vendor = b"SouvenirFixture"
    entries = [
        f"TITLE={TITLE}".encode(),
        f"ARTIST={ARTIST}".encode(),
        f"ALBUM={ALBUM}".encode(),
        f"LYRICS={LYRICS}".encode(),
    ]
    body = struct.pack("<I", len(vendor)) + vendor + struct.pack("<I", len(entries))
    for e in entries:
        body += struct.pack("<I", len(e)) + e
    return body


def flac_picture():
    mime = b"image/png"
    desc = b""
    body = struct.pack(">I", 3)
    body += struct.pack(">I", len(mime)) + mime
    body += struct.pack(">I", len(desc)) + desc
    body += struct.pack(">IIII", 1, 1, 24, 0)
    body += struct.pack(">I", len(PNG)) + PNG
    return body


def write_flac():
    data = b"fLaC"
    data += flac_block(0, b"\x00" * 34)
    data += flac_block(4, vorbis_comment())
    data += flac_block(6, flac_picture(), last=True)
    with open(os.path.join(OUT, "test.flac"), "wb") as fh:
        fh.write(data)


def atom(name, payload):
    return struct.pack(">I", len(payload) + 8) + name + payload


def data_atom(kind, payload):
    return atom(b"data", struct.pack(">II", kind, 0) + payload)


def write_m4a():
    ilst = b"".join([
        atom(b"\xa9nam", data_atom(1, TITLE.encode())),
        atom(b"\xa9ART", data_atom(1, ARTIST.encode())),
        atom(b"\xa9alb", data_atom(1, ALBUM.encode())),
        atom(b"\xa9lyr", data_atom(1, LYRICS.encode())),
        atom(b"covr", data_atom(14, PNG)),
    ])
    meta = atom(b"meta", b"\x00\x00\x00\x00" + atom(b"ilst", ilst))
    udta = atom(b"udta", meta)
    ftyp = atom(b"ftyp", b"M4A \x00\x00\x00\x00M4A isom")
    with open(os.path.join(OUT, "test.m4a"), "wb") as fh:
        fh.write(ftyp + atom(b"moov", udta))


def main():
    os.makedirs(OUT, exist_ok=True)
    write_mp3()
    write_flac()
    write_m4a()
    print("fixtures written to", OUT)


if __name__ == "__main__":
    main()
