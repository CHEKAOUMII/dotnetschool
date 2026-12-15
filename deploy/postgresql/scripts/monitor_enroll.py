"""Private, offline Windows enrollment for the one Nibras monitoring operator."""

import base64
import hashlib
import hmac
import os
from pathlib import Path
import re
import secrets
import time
import tkinter as tk
from tkinter import ttk, messagebox

import cv2
import win32crypt


def qr_pixels(seed):
    # Fixed, non-identifying label. No URL, QR image or secret is written to disk.
    key = base64.b32encode(seed).decode("ascii")
    uri = f"otpauth://totp/Nibras:Monitoring?secret={key}&issuer=Nibras&algorithm=SHA1&digits=6&period=30"
    pixels = cv2.QRCodeEncoder_create().encode(uri)
    pixels = cv2.copyMakeBorder(pixels, 4, 4, 4, 4, cv2.BORDER_CONSTANT, value=255)
    return cv2.resize(pixels, None, fx=5, fy=5, interpolation=cv2.INTER_NEAREST)


def verify(seed, submitted, now):
    if not re.fullmatch(r"[0-9]{6}", submitted):
        return False
    step = int(now) // 30
    for counter in range(max(0, step - 1), step + 2):
        digest = hmac.digest(seed, counter.to_bytes(8, "big"), "sha1")
        offset = digest[-1] & 15
        number = int.from_bytes(digest[offset:offset+4], "big") & 0x7fffffff
        if hmac.compare_digest(f"{number % 1_000_000:06d}", submitted):
            return True
    return False


def settings(name, password, seed):
    if not re.fullmatch(r"[A-Za-z0-9_.@-]{1,128}", name):
        raise ValueError("استخدم حروفًا لاتينية أو أرقامًا أو الرموز _.@- في اسم المستخدم.")
    if not 20 <= len(password) <= 256 or password.isspace():
        raise ValueError("اختر كلمة مرور خاصة بالمراقبة من 20 إلى 256 حرفًا.")
    salt = secrets.token_bytes(16)
    digest = hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt, 600_000, dklen=32)
    verifier = b".".join(map(base64.b64encode, (salt, digest)))
    return (b"MonitoringAuth__Enabled=true\nMonitoringAuth__Username=" + name.encode("ascii")
            + b"\nMonitoringAuth__PasswordHash=" + verifier
            + b"\nMonitoringAuth__TotpSecret=" + base64.b32encode(seed) + b"\n")


def save_private(path, data):
    encrypted = win32crypt.CryptProtectData(data, "Nibras Monitoring", None, None, None, 1)
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("xb") as out:
        out.write(encrypted)


def main():
    target = Path(os.environ["LOCALAPPDATA"]) / "Nibras" / "monitoring.pending.dpapi"
    root = tk.Tk()
    root.title("نبراس  |  ربط تطبيق المصادقة")
    root.option_add("*Font", "{Segoe UI} 12")
    root.resizable(False, False)
    panel = ttk.Frame(root, padding=18)
    panel.pack()

    def label(text):
        ttk.Label(panel, text=text, justify="right", anchor="e", wraplength=480).pack(fill="x", pady=4)

    def field(title, hidden=False):
        label(title)
        box = ttk.Entry(panel, width=42, show="●" if hidden else "", font=("Segoe UI", 12))
        box.pack(fill="x", ipady=3)
        return box

    def reset_panel():
        for child in panel.winfo_children():
            child.destroy()

    def scan():
        name = username.get().strip()
        if password.get() != confirm.get():
            messagebox.showerror("نبراس", "كلمتا المرور غير متطابقتين.", parent=root)
            return
        seed = secrets.token_bytes(20)
        try:
            data = settings(name, password.get(), seed)
        except ValueError as error:
            messagebox.showerror("نبراس", str(error), parent=root)
            return
        pixels = qr_pixels(seed)
        height, width = pixels.shape
        picture = tk.PhotoImage(data=f"P5\n{width} {height}\n255\n".encode() + pixels.tobytes(), format="PPM")
        reset_panel()
        label("افتح Google Authenticator واضغط على + ثم اختر مسح رمز QR.")
        image = ttk.Label(panel, image=picture)
        image.image = picture
        image.pack(pady=6)
        label("لا تشارك صورة الرمز. ستُغلق هذه النافذة بعد خمس دقائق إذا لم تؤكد الربط.")
        code = field("أدخل الأرقام الستة الظاهرة بجانب Nibras لتأكيد الربط على هذا الجهاز")
        code.focus_set()
        expiry = root.after(300000, root.destroy)

        def finish():
            if not verify(seed, code.get().strip(), time.time()):
                messagebox.showerror("نبراس", "تحقّق من ساعة الهاتف وأدخل الرمز الجديد.", parent=root)
                return
            try:
                save_private(target, data)
            except Exception:
                messagebox.showerror("نبراس", "تعذّر الحفظ المحلي. لم يُستبدل أي إعداد سابق.", parent=root)
                return
            root.after_cancel(expiry)
            reset_panel()
            root.unbind("<Return>")
            label("تم التحقق من الرمز وحفظ الإعداد مشفّرًا على هذا الجهاز. يلزم تفعيله على الخادم قبل الدخول.")
            ttk.Button(panel, text="إغلاق", command=root.destroy).pack(pady=10)

        ttk.Button(panel, text="تأكيد الربط وحفظ الإعداد محليًا", command=finish).pack(pady=12)
        root.bind("<Return>", lambda _: finish())

    if target.exists():
        label("يوجد إعداد محفوظ بانتظار التفعيل. لم يتغيّر مفتاح الربط.")
        ttk.Button(panel, text="إغلاق", command=root.destroy).pack(pady=10)
    else:
        label("إعداد خاص بمسؤول مراقبة نبراس على هذا الجهاز. لن تُرسل البيانات إلى الخادم في هذه الخطوة.")
        username = field("اسم المستخدم التقني")
        password = field("كلمة مرور جديدة للمراقبة من 20 حرفًا على الأقل", True)
        confirm = field("أعد كتابة كلمة المرور", True)
        label("تأكّد من خصوصية شاشتك قبل عرض الرمز.")
        ttk.Button(panel, text="عرض رمز الربط QR", command=scan).pack(pady=12)
        username.focus_set()
        root.bind("<Return>", lambda _: scan())
    root.mainloop()


if __name__ == "__main__":
    main()
