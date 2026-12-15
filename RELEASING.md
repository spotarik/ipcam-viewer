# Як випустити нову версію

Програма знаходить оновлення в розділі Releases цього репозиторію (найновіший випуск, не чернетка і не pre-release). Номер версії один для Windows і Mac.

1. Змініть номер у `src/Updater.cs`: `public const string Version = "2.0.1";` (формат `основний.додатковий.виправлення`).
2. Зберіть файли:
   ```powershell
   cmd /c build.cmd
   powershell -ExecutionPolicy Bypass -File tools\make-installer.ps1 -NoBuild
   powershell -ExecutionPolicy Bypass -File tools\make-mac.ps1
   powershell -ExecutionPolicy Bypass -File tools\make-linux.ps1
   ```
   У `dist` з'являться `CctvViewer-Setup.exe`, `CctvViewer-portable.zip`, `CctvViewer-<версія>-mac-arm64.zip` і `CctvViewer-<версія>-linux-x64.tar.gz`.
3. Збережіть зміни в git і надішліть на GitHub (`git commit`, `git push`).
4. На GitHub: **Releases** → **Draft a new release** → **Choose a tag** → впишіть `v2.0.1` (з літерою v, той самий номер) → **Create new tag**.
5. Назва випуску — `2.0.1`. В описі коротко, що нового: перші рядки опису програма показує людям у вікні оновлення.
6. Перетягніть у поле **Attach binaries** чотири файли з `dist`. Назви не змінюйте: програма шукає файл, що закінчується на `-Setup.exe` (Windows), `-mac-arm64.zip` (Mac) і `-linux-x64.tar.gz` (Linux).
7. **Publish release**. Програми, що вже встановлені, запропонують оновлення протягом 12 годин (або одразу після перезапуску чи через «Перевірити оновлення»).

Не викладайте в Releases і в репозиторій `cameras.ini` та журнали (`*.log`): там адреси камер і зашифровані паролі.
