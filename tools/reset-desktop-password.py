#!/usr/bin/env python3
"""Masaüstü uygulamasında (Mag Server Manager, macOS) unutulan panel parolasını sıfırlar.

Kullanım: python3 tools/reset-desktop-password.py <e-posta>

Uygulama kapalı olmalıdır. Önce data klasörünün tamamı yedeklenir, sonra yalnızca ilgili
kullanıcının parola ve kilit alanları güncellenir. Parola ekranda görünmez.
"""
import argparse
import base64
import getpass
import hashlib
import os
import secrets
import shutil
import sqlite3
import struct
import subprocess
import sys
import uuid
from datetime import datetime
from pathlib import Path

DEFAULT_DATA = Path.home() / "Library/Application Support/Mag Server Manager/data"
ITERATIONS = 100_000
MIN_LENGTH = 10


def hash_password(password):
    """ASP.NET Core Identity v3: 0x01 | PRF (2 = HMAC-SHA512) | tur | salt boyu | salt | alt anahtar."""
    salt = os.urandom(16)
    key = hashlib.pbkdf2_hmac("sha512", password.encode("utf-8"), salt, ITERATIONS, 32)
    return base64.b64encode(b"\x01" + struct.pack(">III", 2, ITERATIONS, len(salt)) + salt + key).decode()


def is_in_use(data):
    files = [str(p) for p in (data / "mag.db", data / "mag.db-wal", data / "mag.db-shm") if p.exists()]
    result = subprocess.run(["/usr/sbin/lsof", "-t", "--", *files], capture_output=True, text=True)
    if result.stderr.strip() and not result.stdout.strip():
        sys.exit("Veritabanının kullanımda olup olmadığı anlaşılamadı: " + result.stderr.strip())
    return bool(result.stdout.strip())


def ensure_closed(data):
    if is_in_use(data):
        sys.exit("Mag Server Manager açık. Cmd+Q ile tamamen kapatıp yeniden deneyin. Hiçbir şey değişmedi.")


def read_password():
    while True:
        password = getpass.getpass("Yeni parola (yazarken görünmez): ")
        if (len(password) < MIN_LENGTH
                or not any("a" <= c <= "z" for c in password)
                or not any("A" <= c <= "Z" for c in password)
                or not any("0" <= c <= "9" for c in password)):
            print(f"En az {MIN_LENGTH} karakter, bir büyük harf, bir küçük harf (a-z) ve bir rakam gerekli.")
        elif getpass.getpass("Yeni parola (tekrar): ") != password:
            print("Parolalar aynı değil, yeniden deneyin.")
        else:
            return password


def main():
    parser = argparse.ArgumentParser(description="Masaüstü panel parolasını sıfırlar.")
    parser.add_argument("email")
    parser.add_argument("--data-dir", type=Path, default=DEFAULT_DATA)
    args = parser.parse_args()
    data = args.data_dir

    if not (data / "mag.db").is_file():
        sys.exit(f"Veritabanı bulunamadı: {data / 'mag.db'}")
    if not sys.stdin.isatty():
        sys.exit("Bu betik bir terminalde çalıştırılmalıdır.")
    ensure_closed(data)
    password = read_password()
    ensure_closed(data)

    backup = data.with_name(f"{data.name}-yedek-{datetime.now():%Y%m%d-%H%M%S}")
    shutil.copytree(data, backup)
    print(f"Yedek alındı: {backup}")

    connection = sqlite3.connect(data / "mag.db", isolation_level=None)
    try:
        connection.execute("BEGIN IMMEDIATE")
        updated = connection.execute(
            "UPDATE AspNetUsers SET PasswordHash = ?, SecurityStamp = ?, ConcurrencyStamp = ?, "
            "AccessFailedCount = 0, LockoutEnd = NULL WHERE NormalizedEmail = ?",
            (hash_password(password), secrets.token_hex(16).upper(), str(uuid.uuid4()), args.email.upper()),
        ).rowcount
        if updated != 1:
            connection.execute("ROLLBACK")
            sys.exit(f"Bu e-postayla tek bir kullanıcı bulunamadı ({updated}). Hiçbir şey değişmedi.")
        connection.execute("COMMIT")
    finally:
        connection.close()
    print("Parola sıfırlandı. Uygulamayı açıp yeni parolayla giriş yapabilirsiniz.")


if __name__ == "__main__":
    try:
        main()
    except (KeyboardInterrupt, EOFError):
        sys.exit("\nİptal edildi.")
