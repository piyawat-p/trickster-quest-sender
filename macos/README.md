# การปล่อยรุ่น macOS

แอปใช้ Sparkle อ่านรายการอัปเดตจาก `macos/appcast.xml` บน branch `main` กุญแจส่วนตัวสำหรับลงลายเซ็นอยู่ใน Keychain ของเครื่องที่ทำ release ส่วนกุญแจสาธารณะอยู่ใน `update-public-key.txt`

1. เพิ่มหมายเลขรุ่นแล้วรัน `bash macos/build-release.sh <version>` บน Mac ที่มีกุญแจเดิมใน Keychain สคริปต์จะสร้าง DMG แบบ Universal และ appcast ที่ลงลายเซ็นไว้ใน `build/macos-<version>/`
2. เผยแพร่ DMG ใน GitHub Releases โดยใช้แท็ก `macos-v<version>` และตั้งให้รุ่นนี้ไม่เป็น **Latest** รวมของ repo เพื่อให้ลิงก์ Latest ของ Windows ยังชี้ไปที่ตัวติดตั้ง Windows
3. เมื่อดาวน์โหลด DMG จากหน้า Release ได้แล้ว ให้คัดลอก `build/macos-<version>/appcast.xml` มาที่ `macos/appcast.xml` แล้วส่งขึ้น `main` แอปที่ติดตั้งไว้จึงจะเห็นรุ่นใหม่

ไฟล์ DMG ที่สร้างด้วยสคริปต์นี้ยังไม่ได้ notarize กับ Apple ลายเซ็นของ Sparkle ใช้ตรวจรายการและไฟล์อัปเดต ส่วนการ signing ด้วย Developer ID และ notarization เป็นขั้นตอนแยกสำหรับการติดตั้งครั้งแรก
