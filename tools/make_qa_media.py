"""Generate edge-case media for visual QA (no cover, no lyrics, long titles, plain lyrics)."""

import io
import os
import sys
import wave

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import make_demo as md

OUT = os.path.join(os.environ.get("TEMP", "."), "souvenir-qa")

BASE_TRACK = {
    "file": "track.wav",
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
    ],
}


def tag(title, artist, album, cover=None, lyrics=None):
    frames = b"".join([
        md.text_frame("TIT2", title),
        md.text_frame("TPE1", artist),
        md.text_frame("TALB", album),
    ])
    if cover is not None:
        frames += md.apic_frame(cover)
    if lyrics is not None:
        frames += md.uslt_frame(lyrics)
    return b"ID3\x03\x00\x00" + md.syncsafe(len(frames)) + frames


def write(path, track, title, artist, album, cover, lyrics):
    audio = md.build_audio(track)
    with wave.open(path, "wb") as wav:
        wav.setnchannels(2)
        wav.setsampwidth(2)
        wav.setframerate(md.SR)
        wav.writeframes(audio.tobytes())
    md.append_id3_to_wav(path, tag(title, artist, album, cover, lyrics))


def main():
    os.makedirs(OUT, exist_ok=True)

    cover = io.BytesIO()
    md.make_cover(BASE_TRACK).save(cover, format="PNG")
    png = cover.getvalue()
    lrc = md.build_lrc(BASE_TRACK)

    write(os.path.join(OUT, "04 没有封面.wav"), BASE_TRACK,
          "没有封面", "Souvenir Demo", "Demo Sessions", None, lrc)

    write(os.path.join(OUT, "05 这是一首名字特别特别长的歌曲用来测试标题截断效果.wav"), BASE_TRACK,
          "这是一首名字特别特别长的歌曲用来测试标题截断效果",
          "一个名字同样很长的乐队与它的合作艺术家",
          "一张名字也不短的专辑（特别版）", png, lrc)

    write(os.path.join(OUT, "06 纯文本歌词.wav"), BASE_TRACK,
          "纯文本歌词", "Souvenir Demo", "Demo Sessions", png,
          "第一行歌词\n第二行歌词\n第三行歌词\n第四行歌词\n第五行歌词")

    write(os.path.join(OUT, "07 没有歌词.wav"), BASE_TRACK,
          "没有歌词", "Souvenir Demo", "", png, None)

    print("QA media written to", OUT)
    for name in sorted(os.listdir(OUT)):
        if name.endswith(".wav"):
            print(" -", name)


if __name__ == "__main__":
    main()
