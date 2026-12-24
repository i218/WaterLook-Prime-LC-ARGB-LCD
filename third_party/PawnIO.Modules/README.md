# PawnIO.Modules: AMDFamily17.bin

The official signed module of the [PawnIO](https://pawnio.eu) driver for AMD processor families 17h–1Ah.
WaterLook calls only its `ioctl_read_smn`: a read of the SMN register `0x59800` (Tctl temperature).

- Source: https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12, archive `release_0_2_12.zip`
  (sha256 `09698897ce19b92f1043a2e322cfcf0b1fe823e0b576971b178a65244fb0af9d`, matches GitHub).
- Module source code: `AMDFamily17.p` in the same repository.
- License: LGPL-2.1-or-later, see [COPYING](COPYING).

The driver itself is not part of this project: it is installed separately with `PawnIO_setup.exe`
(https://github.com/namazso/PawnIO.Setup/releases, 2.2.0, signed by namazso).
