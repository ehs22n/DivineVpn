# راهنمای جامع ساخت، بهینه‌سازی و نگهداری کانفیگ‌های پنل `3X-UI` برای DivineVpn

این فایل یک راهنمای کامل و قابل بازتولید برای ساخت تمام اینباندهای بهینه و پایدار روی سرور `3X-UI` (`Xray-core`) است تا VPN روی همه اینترنت‌های ایران (همراه اول، ایرانسل، رایتل، مخابرات، شاتل، فیبر نوری، Wi-Fi و 4G/5G) با سرعت بالا، بدون قطعی و بدون نیاز به رمزنگاری `divine://` کار کند.

> **نکته امنیتی:** در این راهنما از متغیرهای نمونه (`<SERVER_IP>`, `<CLIENT_UUID>`, `<TROJAN_PASSWORD>`, `<PUBLIC_KEY>`, `<SHORT_ID>`) استفاده شده است. مقادیر واقعی سرور خودتان را در فایل محلی `docs/my-live-configs.local.md` (که در `.gitignore` ایگنور شده) یا داخل پنل `3X-UI` جایگزین کنید.

---

## ۱. معماری توصیه‌شده سرور (Nginx + 3X-UI)

برای عبور مطمئن از فیلترینگ روی اپراتورهای مختلف، پورت **443** به‌عنوان پورت اصلی توسط `nginx` مالتی‌پلکس می‌شود و پورت‌های مستقیم **8443** (TCP Reality)، **2083** (HTTPUpgrade TLS) و **8444** (UDP TUIC) در فایروال باز هستند:

| اولویت (Sub Order) | نام پیشنهادی اینباند | پروتکل و ترنسپورت | پورت بیرونی | Listen / پورت داخلی | کاربرد روی اینترنت‌های ایران |
|---:|---|---|---|---|---|
| 1 | `VLESS-Reality-8443` | VLESS + TCP + Reality (`xtls-rprx-vision`) | `8443` | `""` (همه IPها) : `8443` | سرعت بسیار بالا، پورت مستقیم Reality |
| 2 | `VLESS-Reality-443` | VLESS + TCP + Reality (`xtls-rprx-vision`) | `443` | `127.0.0.1:10447` (پشت nginx) | پرچمدار پورت 443؛ بهترین پایداری روی اینترنت‌های محدود |
| 3 | `Trojan-gRPC` | Trojan + gRPC + TLS (`h2`) | `443` | `127.0.0.1:10453` (پشت nginx) | عبور عالی از DPI در شبکه همراه اول و ایرانسل |
| 4 | `VLESS-HTTPUpgrade-2083` | VLESS + HTTPUpgrade + TLS (`http/1.1`) | `2083` | `""` (همه IPها) : `2083` | جایگزین سریع پورت 443 با شبیه‌سازی ترافیک وب |
| 5 | `VLESS-WS` | VLESS + WebSocket + TLS (`http/1.1`) | `443` | `127.0.0.1:10451` (پشت nginx) | پشتیبان مطمئن برای اینترنت‌های سخت‌گیر |
| 6 | `VMess-WS` | VMess + WebSocket + TLS (`http/1.1`) | `443` | `127.0.0.1:10452` (پشت nginx) | پشتیبان ثانویه روی پورت 443 |
| *(خارج از ساب)* | `XHTTP` | VLESS + XHTTP + Reality (`mode: auto`) | `443` | `127.0.0.1:10444` (پشت nginx) | قابل استفاده در هسته `Xray-core` |
| *(خارج از ساب)* | `Hysteria2` | Hysteria2 + UDP TLS (`h3`) | `443/udp` | `""` : `443` | مناسب شبکه‌های با پکت‌لاس یا ناپایداری TCP |
| *(خارج از ساب)* | `TUIC` | TUIC + UDP TLS (`bbr`, `h3`) | `8444/udp` | `""` : `8444` | مناسب شبکه‌هایی که UDP باز دارند |

---

## ۲. تنظیمات طلایی مشترک برای همه اینباندها (Speed & Anti-Drop)

در پنل `3X-UI` هنگام ساخت یا ادیت هر اینباند TCP/TLS/Reality، مقادیر زیر را رعایت کنید:

1. **تنظیمات `Sockopt` (بسیار مهم برای جلوگیری از تایم‌اوت و افت سرعت):**
   - `tcpKeepAliveInterval`: `15`
   - `tcpKeepAliveIdle`: `30`
   - `tcpcongestion`: `"bbr"`
   - اگر اینباند پشت `nginx` (با `proxy_protocol on`) است: `acceptProxyProtocol: true`؛ اگر مستقیم است: `acceptProxyProtocol: false`.
2. **تنظیمات `Sniffing`:**
   - Enabled: `true`
   - `destOverride`: `["http", "tls", "quic"]`
   - `metadataOnly`: `false`, `routeOnly`: `false`
3. **تنظیمات `Xray Configs` (منوی Xray -> Basics / Routing):**
   - `Overall Routing Strategy` (`domainStrategy`): **`AsIs`** (هرگز روی `IPIfNonMatch` نگذارید تا از تاخیر و مسمومیت DNS جلوگیری شود).
   - `Block Private IPs`: روشن (`geoip:private` -> `blocked`).
   - `Block BitTorrent`: روشن (`bittorrent` -> `blocked`).

---

## ۳. دستورالعمل ساخت هر اینباند (برای ساخت مجدد از صفر)

### الف) `VLESS-Reality-8443` (مستقیم)
- **Remark:** `VLESS-Reality-8443` | **Protocol:** `vless` | **Listen:** *(خالی)* | **Port:** `8443`
- **Client Flow:** `xtls-rprx-vision`
- **Network:** `tcp` (`header.type`: `none`, `acceptProxyProtocol`: `false`)
- **Security:** `reality`
  - **Target / Dest:** `www.samsung.com:443` (یا `www.microsoft.com:443` / `www.apple.com:443`)
  - **SNI (`serverNames`):** `www.samsung.com`
  - **uTLS Fingerprint:** `chrome`
  - **SpiderX:** `/`
  - روی دکمه **Get New Cert** کلیک کنید تا جفت کلید `PrivateKey`/`PublicKey` و `ShortIds` ساخته شود.
- **Share Address Strategy:** `Custom` -> `<SERVER_IP>` | **Sub Order:** `1` | **Exclude from Sub:** `false`

**نمونه لینک خروجی:**
```text
vless://<CLIENT_UUID>@<SERVER_IP>:8443?encryption=none&flow=xtls-rprx-vision&fp=chrome&pbk=<PUBLIC_KEY>&security=reality&sid=<SHORT_ID>&sni=www.samsung.com&spx=%2F&type=tcp#VLESS-Reality-8443
```

---

### ب) `VLESS-Reality-443` (پشت Nginx روی پورت 443)
> **هشدار:** اگر `nginx` روی پورت `443` گوش می‌دهد، هرگز اینباند جدیدی را مستقیماً روی `0.0.0.0:443` TCP نسازید؛ باید روی `127.0.0.1:<INTERNAL_PORT>` بسازید و SNI را با تنظیمات `nginx` هماهنگ نگه دارید.
- **Remark:** `VLESS-Reality-443` | **Protocol:** `vless` | **Listen:** `127.0.0.1` | **Port:** `10447`
- **Client Flow:** `xtls-rprx-vision`
- **Network:** `tcp` (`acceptProxyProtocol`: `true`)
- **Security:** `reality`
  - **Target / Dest:** `cdn.jsdelivr.net:443`
  - **SNI (`serverNames`):** `cdn.jsdelivr.net`
  - **Fingerprint:** `chrome` | **SpiderX:** `/`
- **External Proxy:** `dest: <SERVER_IP>`, `port: 443`, `forceTls: same`
- **Sub Order:** `2` | **Exclude from Sub:** `false`

**نمونه لینک خروجی:**
```text
vless://<CLIENT_UUID>@<SERVER_IP>:443?encryption=none&flow=xtls-rprx-vision&fp=chrome&pbk=<PUBLIC_KEY>&security=reality&sid=<SHORT_ID>&sni=cdn.jsdelivr.net&spx=%2F&type=tcp#VLESS-Reality-443
```

---

### ج) `Trojan-gRPC` (پشت Nginx روی پورت 443)
- **Remark:** `Trojan-gRPC` | **Protocol:** `trojan` | **Listen:** `127.0.0.1` | **Port:** `10453`
- **Network:** `grpc` | **serviceName:** `ynizwghd` (هماهنگ با بلاک `location` در nginx)
- **Security:** `none` (چون TLS روی `nginx` ترمینیت می‌شود)
- **External Proxy:** `dest: <SERVER_IP>`, `port: 443`, `forceTls: tls`, `alpn: ["h2"]`, `fingerprint: chrome`
- **Sub Order:** `3` | **Exclude from Sub:** `false`

**نمونه لینک خروجی:**
```text
trojan://<TROJAN_PASSWORD>@<SERVER_IP>:443?alpn=h2&fp=chrome&security=tls&serviceName=ynizwghd&type=grpc#Trojan-gRPC
```

---

### د) `VLESS-HTTPUpgrade-2083` (مستقیم با گواهی TLS)
- **Remark:** `VLESS-HTTPUpgrade-2083` | **Protocol:** `vless` | **Listen:** *(خالی)* | **Port:** `2083`
- **Client Flow:** *(خالی)*
- **Network:** `httpupgrade` | **Path:** `/hu85fast` | **Host:** *(خالی)*
- **Security:** `tls` | **SNI:** `<SERVER_IP>` | **ALPN:** `["http/1.1"]` | **Fingerprint:** `chrome`
- **Certificates:** `certificateFile: /root/cert/ip/fullchain.pem`, `keyFile: /root/cert/ip/privkey.pem`
- **Share Address Strategy:** `Custom` -> `<SERVER_IP>` | **Sub Order:** `4` | **Exclude from Sub:** `false`

**نمونه لینک خروجی:**
```text
vless://<CLIENT_UUID>@<SERVER_IP>:2083?alpn=http%2F1.1&encryption=none&fp=chrome&path=%2Fhu85fast&security=tls&sni=<SERVER_IP>&type=httpupgrade#VLESS-HTTPUpgrade-2083
```

---

### هـ) `VLESS-WS` و `VMess-WS` (پشت Nginx روی پورت 443)
- **`VLESS-WS`:** Listen `127.0.0.1:10451`, Network `ws`, Path `/9uaog8jwsw`, Security `none`, External Proxy `dest: <SERVER_IP>, port: 443, forceTls: tls, alpn: ["http/1.1"], fp: chrome`, Sub Order `5`.
- **`VMess-WS`:** Listen `127.0.0.1:10452`, Network `ws`, Path `/lpycksk3e9`, Security `none`, External Proxy `dest: <SERVER_IP>, port: 443, forceTls: tls, alpn: ["http/1.1"], fp: chrome`, Sub Order `6`.

---

### و) کانفیگ‌های پیشرفته اختیاری (`XHTTP`, `Hysteria2`, `TUIC`)
- **`XHTTP` (فقط هسته `Xray-core`):** Listen `127.0.0.1:10444`, Network `xhttp`, Path `/5soshwwujb`, Mode `auto`, Reality `price.isuperman-projects.space:443`, `acceptProxyProtocol: true`, External Proxy `443`.
- **`Hysteria2` (فقط هسته `sing-box`):** Port `443` UDP, TLS با گواهی `/root/cert/ip/fullchain.pem`, ALPN `["h3"]`, Masquerade HTML (`200 OK`).
- **`TUIC` (فقط هسته `sing-box`):** Port `8444` UDP, `congestion_control: "bbr"`, `udp_relay_mode: "native"`, TLS با گواهی `/root/cert/ip/fullchain.pem`, ALPN `["h3"]`.

---

## ۴. راهنمای کارکرد پایدار روی همه اینترنت‌ها (موبایل و دسکتاپ)

1. **تنظیمات پیشنهادی داخل اپلیکیشن DivineVpn (اندروید، ویندوز، لینوکس):**
   - **Core Engine:** روی **`sing-box`** بگذارید (از تمام پروتکل‌ها پشتیبانی می‌کند و سرعت بالایی دارد؛ اگر خواستید از `XHTTP` استفاده کنید به `Xray-core` تغییر دهید).
   - **Routing Mode:** روی **`Bypass Iran`** بگذارید (سایت‌ها و سرویس‌های داخلی مثل بانک‌ها با سرعت عادی مستقیم باز می‌شوند و بقیه ترافیک از VPN عبور می‌کند).
   - **Auto-Reconnect Watchdog** و **Multi-Node Failover Pool:** هر دو را **روشن** نگه دارید تا اگر اینترنت موبایل از 4G به Wi-Fi یا برعکس جابه‌جا شد یا یک سرور کند/قطع شد، بدون قطعی به سرور بعدی سوئیچ شود.
   - **TLS Fragment (DPI Bypass):** به‌صورت پیش‌فرض **خاموش** بگذارید برای بیشترین سرعت؛ اما اگر روی یک اینترنت خیلی محدود (مثلاً همراه اول یا اینترنت سازمانی) کانفیگ‌های TLS/WS وصل نشدند، این گزینه را از Settings **روشن** کنید.
   - **Desktop Mode (ویندوز/لینوکس):** حالت استاندارد **System Proxy** سریع و بدون نیاز به دسترسی Administrator است؛ حالت **TUN Mode** نیز برای پروکسی کردن کل سیستم و بازی‌ها/برنامه‌هایی که System Proxy نمی‌گیرند آماده و بدون لوپ است (با اجرای ادمین).

---

## ۵. دستورات نگهداری روی VPS (حذف دائمی `divine://` از Nginx و باز کردن پورت‌ها)

در پنل `3X-UI` هیچ گزینه‌ای برای تولید رمزنگاری `divine://` وجود ندارد (`Information -> Encode` در `3X-UI` فقط Base64 استاندارد است). رمزنگاری `divine://v1.` روی لینک سابسکریپشن توسط یک سرویس میانی یا کانفیگ `nginx` روی سرور VPS در مسیر `/miv2wu8rmq7c/` اعمال می‌شود.

برای حذف دائمی آن از سرور، با SSH وارد VPS شوید و این دستورات را اجرا کنید:

```bash
# ۱. پیدا کردن محل سرویس یا کانفیگ nginx که divine:// را تولید می‌کند:
grep -rn "miv2wu8rmq7c\|divine" /etc/nginx /opt /root /etc/systemd/system 2>/dev/null

# ۲. در کانفیگ nginx (معمولاً /etc/nginx/sites-enabled/... یا /etc/nginx/conf.d/...),
# مطمئن شوید بلاک زیر مستقیماً به پورت سابسکریپشن 3X-UI (127.0.0.1:2097) پروکسی می‌شود
# و به سرویس میانی/اسکریپت رمزنگار اشاره نمی‌کند:
```

نمونه بلاک استاندارد `nginx` بدون رمزنگاری `divine://`:
```nginx
location /miv2wu8rmq7c/ {
    proxy_pass http://127.0.0.1:2097/miv2wu8rmq7c/;
    proxy_set_header Host $host;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
}
```

سپس سرویس میانی (در صورت وجود) را متوقف کرده و `nginx` را ری‌لود کنید:
```bash
nginx -t && systemctl reload nginx
```

### اگر بعداً خواستید پورت‌های مستقیم جدیدی (مثل `2053` یا `2087`) به پنل اضافه کنید:
حتماً ابتدا پورت را در فایروال سرور باز کنید تا تایم‌اوت نخورد:
```bash
ufw allow 2053/tcp
ufw allow 2087/tcp
ufw status
```
