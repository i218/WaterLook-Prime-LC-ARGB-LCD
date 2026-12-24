# PawnIO.Modules: AMDFamily17.bin

Официальный подписанный модуль драйвера [PawnIO](https://pawnio.eu) для процессоров AMD семейств 17h–1Ah.
Программа вызывает из него только `ioctl_read_smn` — чтение регистра SMN `0x59800` (температура Tctl).

- Источник: https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12, архив `release_0_2_12.zip`
  (sha256 `09698897ce19b92f1043a2e322cfcf0b1fe823e0b576971b178a65244fb0af9d`, совпал с GitHub).
- Исходник модуля: `AMDFamily17.p` в том же репозитории.
- Лицензия: LGPL-2.1-or-later, текст — [COPYING](COPYING).

Сам драйвер в проект не входит: его ставят отдельно установщиком `PawnIO_setup.exe`
(https://github.com/namazso/PawnIO.Setup/releases, 2.2.0, подписан namazso).
