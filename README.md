# MEP AUTO BIM for Autodesk Revit (2020–2027)

**Prepared by eng.ahmed reda** — Senior Mechanical Engineer (MEP & Fire/Life Safety)

إضافة مستقلة أوتوماتيكية بالكامل لبرنامج **Autodesk Revit (2020–2027)** لبناء أنظمة MEP والسلامة المعمارية ثلاثية الأبعاد (Native 3D BIM) مع تابة **`Arch`** مدمجة داخل كل نظام تسحب جميع **`Floor Plans`** تلقائياً وتفحص المعماري (Host + `RevitLinkInstance`) فور تعليم الدور بدون أي زر مسح.

## الأنظمة المدمجة (100% أوتوماتيك)
1. **Fire Fighting 3D (`AutoFireFighting3DEngine`):** نقطة الرايزر فقط ← شبكة الرشاشات (`Pipe.Create` + كيعان ومشتركات ومساليب الريفت من `Routing Preferences` + `Drops/Arm-Overs`) + شبكة صناديق الحريق **`FHC`** على الجدران المقفولة للطرقات (`DN65`) + `ZCV / TDV / PRV / Breeching Inlet`.
2. **HVAC & Smoke Extract 3D (`AutoHvacAndSmoke3DEngine`):** جدول `ACH / CFM` تفاعلي لكل غرفة ← ديفيوزرات بقيمة `CFM` داخل الـ `Connector` + صاج 3D (`Duct.Create` + `45° Take-Off & VCD`) + سحب الدخان (`SEF`) + تركيب **`FSD`** تلقائياً عند اختراق جدران الحريق.
3. **Fire Alarm, CO, Emergency Lighting & EXIT (`AutoFireAlarmAndLighting3DEngine`):** كواشف `SD/HD/MD/CO` بانتظام `S/2` وترتيب `S-Pattern` + ربط `ElectricalSystem` + `MCP (1.40m)` و`Siren (2.20m)` + إنارة الطوارئ + لافتات **`EXIT Sign`** + أسهم اتجاهات الهروب.
4. **Life Safety BIM (`AutoLifeSafetyEngine`):** وضع **الشخص الواقف** في أبعد نقطة (`300mm` من الجدران) + **`PathOfTravel`** الأصلي لحساب ورسم `Travel Distance` و`Common Path` + **مناطق الخروج وواجهات الهروب** (`FilledRegion`) + تلوين جدران الحريق (`2-HR / 1-HR`) + جدول الامتثال (`SBC 201 / NFPA 101`).

## البناء السحابي وإصدار ملف Setup.exe عبر GitHub Actions
1. ارفع محتويات المستودع على GitHub (لا ترفع مجلد `Online_Revit_KeyGen_Script`).
2. أضف Secret باسم **`REVIT_LICENSE_WEBHOOK_URL`** من `Settings → Secrets and variables → Actions` وضع فيه رابط Google Apps Script (`/exec`).
3. افتح تبويب **Actions** ← اختر **`Build & Publish MEP AUTO BIM (Revit 2020-2027)`** ← اضغط **`Run workflow`** وأدخل رقم الإصدار (مثلاً `1.3.0`).
4. بعد انتهاء البناء حمّل **`MepAutoBim_Revit_Setup_v1.3.0.exe`** من تبويب **Releases**.
