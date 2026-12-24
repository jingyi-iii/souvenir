"""Generate demo tracks (WAV + ID3v2.3 tags: cover art and LRC lyrics)."""

import io
import math
import os
import struct
import wave

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

OUT_DIR = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "demo")
FONT_BOLD = r"C:\Windows\Fonts\msyhbd.ttc"
FONT_REG = r"C:\Windows\Fonts\msyh.ttc"

SR = 44100
DURATION = 52.0

TRACKS = [
    {
        "file": "01 夜航.wav",
        "title": "夜航",
        "artist": "Souvenir Demo",
        "album": "Demo Sessions",
        "top": (18, 26, 58),
        "bottom": (86, 54, 128),
        "accent": (196, 176, 255),
        "chords": [(220.0, 261.63, 329.63), (174.61, 220.0, 261.63), (196.0, 246.94, 293.66), (164.81, 207.65, 246.94)],
        "lyrics": [
            "城市把灯举过头顶",
            "像一场不睡的潮汐",
            "我在末班的地铁里",
            "数着窗外倒退的星",
            "",
            "风穿过高架的缝隙",
            "带走白天所有的姓名",
            "而我只要一小片安静",
            "够放下这一夜的飞行",
            "",
            "如果云层也会疲惫",
            "就让它落成一场雨",
            "落在你走过的街尾",
            "替我轻轻说一句 晚安",
        ],
    },
    {
        "file": "02 雨停之后.wav",
        "title": "雨停之后",
        "artist": "Souvenir Demo",
        "album": "Demo Sessions",
        "top": (10, 46, 48),
        "bottom": (32, 92, 88),
        "accent": (150, 235, 214),
        "chords": [(261.63, 329.63, 392.0), (220.0, 261.63, 329.63), (174.61, 220.0, 261.63), (196.0, 246.94, 293.66)],
        "lyrics": [
            "雨停在下午四点",
            "屋檐还在慢慢滴答",
            "行道树抖落一身水",
            "把影子还给地面",
            "",
            "有人推开一扇窗",
            "有人把伞收进行囊",
            "空气里浮着青草味",
            "像一句迟到的回答",
            "",
            "世界重新变得很轻",
            "轻得能听见心跳声",
            "我们都曾淋过一场雨",
            "才学会喜欢晴天",
        ],
    },
    {
        "file": "03 慢速列车.wav",
        "title": "慢速列车",
        "artist": "Souvenir Demo",
        "album": "Demo Sessions",
        "top": (58, 34, 14),
        "bottom": (120, 74, 32),
        "accent": (255, 214, 156),
        "chords": [(196.0, 246.94, 293.66), (146.83, 196.0, 246.94), (164.81, 207.65, 246.94), (174.61, 220.0, 261.63)],
        "lyrics": [
            "这趟车开得很慢",
            "慢到能看清每一片田",
            "电线杆一根一根",
            "把黄昏分成了几段",
            "",
            "行李架上放着旧梦",
            "车窗外是倒退的从前",
            "有人在过道轻声唱",
            "唱得比时间更悠闲",
            "",
            "不必急着抵达终点",
            "风景本来就在路上",
            "等最后一盏灯熄灭",
            "我们就到站了",
        ],
    },
]


def envelope(n, fade=0.02):
    env = np.ones(n)
    f = int(SR * fade)
    env[:f] = np.linspace(0, 1, f)
    env[-f:] = np.linspace(1, 0, f)
    return env


def build_audio(track):
    n = int(SR * DURATION)
    t = np.arange(n) / SR
    audio = np.zeros(n)

    chords = track["chords"]
    bar = DURATION / (len(chords) * 2.0)

    for i, chord in enumerate(chords * 2):
        start = int(i * bar * SR)
        end = min(n, int((i + 1) * bar * SR) + int(0.6 * SR))
        seg = end - start
        if seg <= 0:
            continue
        local = np.arange(seg) / SR

        pad = np.zeros(seg)
        for j, freq in enumerate(chord):
            detune = 1.0 + (j - 1) * 0.0016
            pad += 0.5 * np.sin(2 * math.pi * freq * detune * local)
            pad += 0.18 * np.sin(2 * math.pi * freq * 2 * detune * local)
            pad += 0.06 * np.sin(2 * math.pi * freq * 3 * local)

        pad *= np.exp(-local * 0.55) * envelope(seg, 0.08)

        arp = np.zeros(seg)
        step = bar / 4
        for k in range(4):
            s = int(k * step * SR)
            if s >= seg:
                break
            note = chord[k % len(chord)] * (2 if k % 2 else 1)
            length = min(seg - s, int(0.9 * SR))
            lt = np.arange(length) / SR
            tone = np.sin(2 * math.pi * note * lt) + 0.3 * np.sin(2 * math.pi * note * 2 * lt)
            tone *= np.exp(-lt * 3.4) * 0.16
            arp[s:s + length] += tone

        audio[start:end] += (pad * 0.22 + arp)

    # gentle noise wash
    rng = np.random.default_rng(7)
    noise = rng.normal(0, 1, n)
    kernel = np.ones(400) / 400
    noise = np.convolve(noise, kernel, mode="same") * 0.02
    audio += noise

    audio *= envelope(n, 2.5)
    peak = np.max(np.abs(audio)) or 1.0
    audio = audio / peak * 0.55

    left = audio
    right = np.roll(audio, 220) * 0.96
    stereo = np.stack([left, right], axis=1)
    return (stereo * 32767).astype(np.int16)


def make_cover(track):
    size = 900
    top = np.array(track["top"], dtype=np.float32)
    bottom = np.array(track["bottom"], dtype=np.float32)

    yy = np.linspace(0, 1, size, dtype=np.float32)[:, None]
    grad = top[None, :] * (1 - yy) + bottom[None, :] * yy
    grad = np.repeat(grad[:, None, :], size, axis=1)
    img = Image.fromarray(grad.astype(np.uint8), "RGB")

    glow = Image.new("RGB", (size, size), (0, 0, 0))
    draw = ImageDraw.Draw(glow)
    accent = tuple(int(c) for c in track["accent"])
    draw.ellipse((size * 0.44, -size * 0.10, size * 1.10, size * 0.62), fill=accent)
    draw.ellipse((-size * 0.22, size * 0.52, size * 0.42, size * 1.12), fill=tuple(int(c * 0.7) for c in accent))
    glow = glow.filter(ImageFilter.GaussianBlur(150))
    img = Image.blend(img, glow, 0.42)

    # smooth bottom vignette so text stays readable without a visible seam
    arr = np.asarray(img).astype(np.float32)
    ramp = np.clip((np.arange(size, dtype=np.float32) - size * 0.52) / (size * 0.48), 0, 1)[:, None, None]
    arr = arr * (1 - 0.45 * ramp)
    img = Image.fromarray(arr.clip(0, 255).astype(np.uint8), "RGB")

    draw = ImageDraw.Draw(img)
    title_font = ImageFont.truetype(FONT_BOLD, 96)
    meta_font = ImageFont.truetype(FONT_REG, 30)
    small_font = ImageFont.truetype(FONT_REG, 24)

    draw.text((80, size - 250), track["title"], font=title_font, fill=(255, 255, 255))
    draw.text((84, size - 128), track["artist"], font=meta_font, fill=(255, 255, 255, 200))
    draw.text((84, 74), "SOUVENIR", font=small_font, fill=(255, 255, 255, 110))
    draw.line((84, size - 160, 84 + 70, size - 160), fill=tuple(int(c) for c in track["accent"]), width=4)

    return img


def build_lrc(track):
    lines = [f"[ti:{track['title']}]", f"[ar:{track['artist']}]", f"[al:{track['album']}]", "[by:Souvenir]", ""]
    start = 1.2
    step = 3.2
    index = 0
    for i, line in enumerate(track["lyrics"]):
        stamp = start + i * step
        m = int(stamp // 60)
        s = stamp % 60
        lines.append(f"[{m:02d}:{s:05.2f}]{line}")
        index += 1
    return "\n".join(lines)


def syncsafe(value):
    return bytes([(value >> 21) & 0x7F, (value >> 14) & 0x7F, (value >> 7) & 0x7F, value & 0x7F])


def text_frame(frame_id, text):
    data = b"\x01" + text.encode("utf-16")
    return frame_id.encode("ascii") + struct.pack(">I", len(data)) + b"\x00\x00" + data


def apic_frame(png_bytes):
    data = b"\x01" + b"image/png\x00" + b"\x03" + b"\xff\xfe\x00\x00" + png_bytes
    return b"APIC" + struct.pack(">I", len(data)) + b"\x00\x00" + data


def uslt_frame(text):
    data = b"\x01" + b"chi" + b"\xff\xfe\x00\x00" + text.encode("utf-16")
    return b"USLT" + struct.pack(">I", len(data)) + b"\x00\x00" + data


def build_id3(track, png_bytes):
    frames = b"".join([
        text_frame("TIT2", track["title"]),
        text_frame("TPE1", track["artist"]),
        text_frame("TALB", track["album"]),
        apic_frame(png_bytes),
        uslt_frame(build_lrc(track)),
    ])
    return b"ID3\x03\x00\x00" + syncsafe(len(frames)) + frames


def append_id3_to_wav(path, tag):
    with open(path, "rb") as fh:
        data = bytearray(fh.read())

    assert data[:4] == b"RIFF" and data[8:12] == b"WAVE"
    pos = 12
    while pos + 8 <= len(data):
        chunk_id = data[pos:pos + 4]
        chunk_size = struct.unpack("<I", data[pos + 4:pos + 8])[0]
        pos += 8 + chunk_size + (chunk_size & 1)
        if chunk_id == b"data":
            break

    end = pos
    payload = tag + (b"\x00" if len(tag) % 2 else b"")
    data[end:end] = b"id3 " + struct.pack("<I", len(tag)) + payload

    struct.pack_into("<I", data, 4, len(data) - 8)
    with open(path, "wb") as fh:
        fh.write(data)


def main():
    os.makedirs(OUT_DIR, exist_ok=True)

    for track in TRACKS:
        path = os.path.join(OUT_DIR, track["file"])
        audio = build_audio(track)
        with wave.open(path, "wb") as wav:
            wav.setnchannels(2)
            wav.setsampwidth(2)
            wav.setframerate(SR)
            wav.writeframes(audio.tobytes())

        cover = make_cover(track)
        buf = io.BytesIO()
        cover.save(buf, format="PNG")
        png = buf.getvalue()

        with open(os.path.join(OUT_DIR, os.path.splitext(track["file"])[0] + ".png"), "wb") as fh:
            fh.write(png)

        append_id3_to_wav(path, build_id3(track, png))

        with open(os.path.join(OUT_DIR, os.path.splitext(track["file"])[0] + ".lrc"), "w", encoding="utf-8") as fh:
            fh.write(build_lrc(track))

        print("created", path, len(png), "bytes cover")


if __name__ == "__main__":
    main()
