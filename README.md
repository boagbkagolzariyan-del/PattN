# PattN-Proton

> این مخزن یک فورک از [patterniha/PattN](https://github.com/patterniha/PattN) است (که خودش فورک [2dust/v2rayN](https://github.com/2dust/v2rayN) است) و تحت همان مجوز **GPL-3.0** منتشر می‌شود. تمام اعتبار PattN و هسته‌ی Aether متعلق به [@patterniha](https://github.com/patterniha) و v2rayN متعلق به [@2dust](https://github.com/2dust) است.
>
> This repository is a fork of [patterniha/PattN](https://github.com/patterniha/PattN) (itself a fork of [2dust/v2rayN](https://github.com/2dust/v2rayN)), released under the same **GPL-3.0** license. All credit for PattN and the Aether core goes to @patterniha, and for v2rayN to @2dust.

**افزوده‌ی این فورک: پروفایل OpenVPN (مثل Proton VPN رایگان) زنجیره‌شده از طریق Aether**

`رایانه ← Aether (WARP / MASQUE) ← OpenVPN روی TCP ← اینترنت`

1. از account.protonvpn.com فایل‌های ‎.ovpn‎ (ترجیحاً TCP) را دانلود کنید و از منوی «سرورها» گزینه‌ی «وارد کردن فایل‌(های) ‎.ovpn‎» یا «افزودن پروفایل OpenVPN» را بزنید (یا متن ‎.ovpn‎ را Paste کنید).
2. در ویرایشگر، نام کاربری و رمز **OpenVPN / IKEv2** را از account.protonvpn.com (نه رمز حساب پروتون) وارد کنید. رمز با DPAPI ویندوز رمزنگاری و ذخیره می‌شود.
3. در «زنجیره از طریق» یکی از پروفایل‌های Aether خود (حتی پروفایل‌های اشتراک) یا «خودکار» را انتخاب کنید.
4. پروفایل OpenVPN را انتخاب و فعال کنید. PattN ابتدا Aether را وصل می‌کند و بعد openvpn.exe را از طریق SOCKS محلی Aether اجرا می‌کند؛ IP خروجی در گزارش نمایش داده می‌شود. اگر OpenVPN نصب نباشد، نصب‌کننده‌ی رسمی همراه برنامه با یک کلیک نصب می‌شود. این پروفایل به دسترسی Administrator نیاز دارد و TUN و پروکسی سیستم را در زمان اتصال کنار می‌گذارد.

**Fork addition: OpenVPN profiles (e.g. Proton VPN free) chained through Aether** — `PC → Aether (WARP/MASQUE) → OpenVPN over TCP → internet`. Import Proton `.ovpn` files (Servers → *Import OpenVPN .ovpn file(s)* / *Add OpenVPN profile* / paste), enter the OpenVPN / IKEv2 username and password from account.protonvpn.com, pick the Aether profile to chain through, and connect. UDP configs are switched to TCP 443; the bundled official OpenVPN MSI installs with one click; PattN must run as administrator for this profile type. Everything else in PattN works as upstream.

---

# PattN

v2rayN fork for Iranians

**تغییرات v2rayN:**

* اضافه شدن cipherSuites و فینگرپرینت unsafe در تنظیمات و شیرلینک.

* اضافه شدن هسته‌ی aether

**تغییرات Xray-core:**

* امکان اتصال به کانفیگ‌های غیر رمزنگاری شده برای آدرس‌های عمومی در VLESS و TROJAN


## حمایت

اگر کارهای بنده باعث دسترسی شما به اینترنت آزاد شده است ممنون میشم حمایتی هم از اینجانب انجام دهید

`USDT (BEP20)`: 0x76a768B53Ca77B43086946315f0BDF21156bF424

`USDT (TRC20)`: TU5gKvKqcXPn8itp1DouBCwcqGHMemBm8o

`TON (TON)`: UQAc-mZB3y7uxWHKiMmq0ORZEYgycWDWZ4V1k73HsXvTJx-i

@patterniha
