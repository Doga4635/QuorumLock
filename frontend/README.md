# QuorumLock frontend

Node.js 20.19+ veya 22.12+ ile:

1. `npm ci` çalıştırın.
2. `.env.example` dosyasını `.env.local` olarak kopyalayın. Varsayılan API adresi `http://localhost:5000`.
3. Backend’i `Development` ortamında bu adreste çalıştırın. Demo verisi için mevcut SQL Server bağlantısı (`ConnectionStrings__QuorumLock`), JWT imzalama anahtarı (`Jwt__SigningKey`, en az 32 bayt), `DemoData__Enabled=true` ve `DemoData__Password` ayarlarını verin.
4. Demo hesap düğmelerinin hem kullanıcı adını hem parolayı doldurması için `VITE_DEMO_PASSWORD` değerini seed sırasında kullanılan **demo** parolasıyla eşleştirin. `VITE_*` değerleri tarayıcıya açıktır; burada gerçek parola veya JWT imzalama anahtarı kullanmayın. Ayar yoksa düğmeler yalnızca kullanıcı adını doldurur.
5. `npm run dev` çalıştırın ve [http://localhost:5173](http://localhost:5173) adresini açın.

`npm run build` TypeScript denetimini ve üretim derlemesini çalıştırır.
