# Trickster Quest Sender — Windows

แอป Windows (C# / .NET 8 / WPF) ใช้จุดที่จับไว้เปิดและปิดบทสนทนา แล้วอ่านปุ่ม `[1]` ผ่าน Accessibility ของ Chrome หรือ Edge รุ่นปัจจุบัน เปิดหน้าเกมให้เป็นแท็บที่กำลังใช้งานก่อนกด **F8**

รุ่นนี้มีแท็บ **3rd Floor** ให้เลือกใช้ พิกัดในขั้นตอนที่ 3 คือ `(655, -485)` ตามการจัดจอในภาพ ถ้าจัดจอต่างกัน ให้กด **จับตำแหน่ง** ใหม่ก่อนรัน

```
windows/
  TricksterQuestSender.Core/        ตรรกะทั้งหมด (ไม่ผูกกับระบบ) — รันได้ทุก OS
  TricksterQuestSender.Core.Tests/  ชุดทดสอบ (มีเกมจำลอง: เซิร์ฟช้า, กดหาย, ข้อความเปลี่ยน ฯลฯ)
  TricksterQuestSender.Windows/     แอป WPF: คลิก/กดปุ่ม (SendInput), อ่านบทสนทนา (Accessibility), F8/Esc, แท็บ
```

## ทดสอบบน Mac (ไม่ต้องมี Windows)
```bash
brew install --cask dotnet-sdk          # ครั้งแรกครั้งเดียว
dotnet test windows/TricksterQuestSender.Core.Tests     # รันชุดทดสอบตรรกะ
dotnet build windows/TricksterQuestSender.Windows       # เช็กว่าแอป Windows คอมไพล์ผ่าน (รันบน Mac ไม่ได้)
```
ลองกับเกมจริง: ใช้ Windows 11 ARM ใน VM (UTM / VMware Fusion / Parallels) แล้วติดตั้งจาก Setup.exe

## ออกเวอร์ชันใหม่ (อัปเดตอัตโนมัติด้วย Velopack + GitHub Releases)
ครั้งแรก:
1. สร้าง repo บน GitHub (**public** — แอปจะเช็กอัปเดตจาก Releases ของ repo นี้)
2. ในโฟลเดอร์โปรเจกต์:
   ```bash
   git init && git add . && git commit -m "Trickster Quest Sender"
   git remote add origin https://github.com/<you>/<repo>.git
   git push -u origin main
   ```
ทุกครั้งที่จะปล่อยเวอร์ชัน:
```bash
git tag v1.0.0 && git push origin v1.0.0
```
GitHub Actions (`.github/workflows/windows-release.yml`) จะรันเทสต์ → build → ทำ `TricksterQuestSender-win-Setup.exe` → อัปโหลดขึ้น Releases ให้เอง
ไม่ต้องมีเครื่อง Windows

## คนใช้ Windows
1. ดาวน์โหลด `...-Setup.exe` จากหน้า Releases แล้วเปิด (ติดตั้งเอง ไม่ต้องใช้ admin)
2. ครั้งแรก Windows อาจขึ้น “Windows protected your PC” → **More info → Run anyway** (เพราะไฟล์ยังไม่ได้เซ็น)
3. เปิดแอปครั้งต่อไป ถ้ามีเวอร์ชันใหม่จะขึ้นแถบเขียว “อัปเดตแล้วเปิดใหม่”

## ใช้งาน
- **+** (Ctrl+T) เปิดแท็บใหม่ เลือกเพิ่มขั้นตอนเองหรือบันทึกการเล่นหนึ่งรอบ
- ถ้าแท็บเดิมใช้ **หา NPC แล้วคลิก** ขั้นนั้นจะเปลี่ยนเป็น **คลิกตำแหน่งที่จับไว้** ให้กด **จับตำแหน่ง** แล้ววางเมาส์บนตัว NPC
- **บันทึกการเล่น** เมื่อเปิดหน้าเกมแล้ว ให้คลิก NPC กด 1 จนจบ คลิกพื้นที่ว่าง แล้วกด **F8** แอปจะจำพิกัดคลิกและข้อความของแต่ละหน้าผ่าน Accessibility ถ้าอ่านได้ไม่ครบ ขั้นตอนเดิมจะยังอยู่
- ขั้นกด 1 รอให้ Accessibility แสดงหน้าใหม่ก่อนกด ถ้าหน้าค้างเกินเวลาที่ตั้งไว้ แอปจะหยุดเพื่อกันการกดซ้ำ
- **ชั้นหอคอย** ใช้ชื่อไอเทม `Chaos Integer.<ชั้น>Byte` ในบทสนทนาเพื่อตรวจชั้นและหาหน้าสุดท้าย
- ช่องหน้าสุดท้าย / ต้องเจอ / หยุดทันที ใส่หลายแบบได้โดยคั่นด้วย `|`
- **ทดสอบอ่านปุ่ม [1]** ใช้ตอนเปิดกล่อง NPC อยู่ เพื่อดูข้อความที่แอปอ่านได้
- **F8** เริ่มหรือหยุด · **Esc** หยุดหรือยกเลิกการบันทึก · **Ctrl+Shift+R** บันทึกใหม่
