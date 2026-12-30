// Keep the incoming LpcIO implementation and its detection/bridge changes. Also retain current-branch support by mapping ID 0xD282 to Chip.NCT6116D and including Chip.NCT6116D in the Nct677X dispatch; preserve F81804 detection and dispatch.
    private IGigabyteController FindGigabyteEC(LpcPort port, Chip chip, Motherboard motherboard)
    {
        // The controller only affects the 2nd ITE chip if present, and only a few
        // models are known to use this controller.
        // IT8795E likely to need this too, but may use different registers.
        if (motherboard.Manufacturer != Manufacturer.Gigabyte || port.RegisterPort != 0x4E || chip is not (Chip.IT8790E or Chip.IT8792E or Chip.IT87952E))
            return null;

        Vendor vendor = DetectVendor();

        IGigabyteController gigabyteController = FindGigabyteEcUsingSmfi(port);
        if (gigabyteController != null)
            return gigabyteController;

        // ECIO is only available on AMD motherboards with IT8791E/IT8792E/IT8795E.
        if (chip == Chip.IT8792E && vendor == Vendor.AMD)
        {
            gigabyteController = EcioPortGigabyteController.TryCreate(port);
            if (gigabyteController != null)
                return gigabyteController;
        }

        return null;

        Vendor DetectVendor()
        {
            string manufacturer = motherboard.SMBios.Processors[0].ManufacturerName;
            if (manufacturer.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) != -1)
                return Vendor.Intel;

            if (manufacturer.IndexOf("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase) != -1 || manufacturer.StartsWith("AMD", StringComparison.OrdinalIgnoreCase))
                return Vendor.AMD;

            return Vendor.Unknown;
        }
    }

    private static bool IsInvalidRuntimeBase(ushort address)
    {
        return address < 0x100 || (address & 0xF007) != 0;
    }

    private static ISuperIoRegister CreateWinbondNuvotonRegister
    (
        LpcPort port,
        byte chipId,
        byte revision,
        byte logicalDeviceNumber,
        ushort address,
        Chip chip)
    {
        bool usesNuvotonEsio = chip is Chip.NCT6683D or Chip.NCT6686D or Chip.NCT6687D or Chip.NCT6687DR;

        return port.CreateSuperIoRegister(new SuperIoRuntimeRegistration
        {
            Vendor = SuperIoRuntimeVendor.NuvotonWinbond,
            AccessKind = usesNuvotonEsio ? SuperIoRuntimeKind.NuvotonEsio : SuperIoRuntimeKind.BankedIndexedIo,
            RawChipId = CreateRawChipId(chipId, revision),
            RawRevision = revision,
            ConfigIndexPort = port.RegisterPort,
            ConfigDataPort = port.ValuePort,
            RuntimeIndexPort = (ushort)(address + 0x05),
            RuntimeDataPort = (ushort)(address + 0x06),
            RuntimeBankPort = (ushort)(address + (usesNuvotonEsio ? 0x04 : 0x06)),
            BaseAddress = address,
            LogicalDeviceNumber = logicalDeviceNumber,
            BankSelectRegister = usesNuvotonEsio ? (byte)0 : (byte)0x4E,
            RuntimeAddressRegister = BASE_ADDRESS_REGISTER,
        });
    }

    private static ISuperIoRegister CreateFintekRegister
    (
        LpcPort port,
        byte chipId,
        byte revision,
        byte logicalDeviceNumber,
        ushort address)
    {
        return port.CreateSuperIoRegister(new SuperIoRuntimeRegistration
        {
            Vendor = SuperIoRuntimeVendor.Fintek,
            AccessKind = SuperIoRuntimeKind.IndexedIo,
            RawChipId = CreateRawChipId(chipId, revision),
            RawRevision = revision,
            ConfigIndexPort = port.RegisterPort,
            ConfigDataPort = port.ValuePort,
            RuntimeIndexPort = (ushort)(address + 0x05),
            RuntimeDataPort = (ushort)(address + 0x06),
            BaseAddress = address,
            LogicalDeviceNumber = logicalDeviceNumber,
            RuntimeAddressRegister = BASE_ADDRESS_REGISTER,
        });
    }

    private static ISuperIoRegister CreateIteEnvironmentRegister
    (
        LpcPort port,
        ushort chipId,
        byte revision,
        ushort address,
        Chip chip)
    {
        return port.CreateSuperIoRegister(new SuperIoRuntimeRegistration
        {
            Vendor = SuperIoRuntimeVendor.Ite,
            AccessKind = SuperIoRuntimeKind.IndexedIo,
            RawChipId = CreateRawChipId(chipId, revision),
            RawRevision = revision,
            ConfigIndexPort = port.RegisterPort,
            ConfigDataPort = port.ValuePort,
            RuntimeIndexPort = (ushort)(address + 0x05),
            RuntimeDataPort = (ushort)(address + 0x06),
            BaseAddress = address,
            LogicalDeviceNumber = IT87_ENVIRONMENT_CONTROLLER_LDN,
            RuntimeAddressRegister = BASE_ADDRESS_REGISTER,
            ValidateSelectedRegister = chip != Chip.IT8688E,
        });
    }

    private static ISuperIoRegister CreateIteGpioRegister
    (
        LpcPort port,
        ushort chipId,
        byte revision,
        ushort gpioAddress,
        Chip chip)
    {
        return port.CreateSuperIoRegister(new SuperIoRuntimeRegistration
        {
            Vendor = SuperIoRuntimeVendor.Ite,
            AccessKind = SuperIoRuntimeKind.DirectIo,
            RawChipId = CreateRawChipId(chipId, revision),
            RawRevision = revision,
            ConfigIndexPort = port.RegisterPort,
            ConfigDataPort = port.ValuePort,
            RuntimeDataPort = gpioAddress,
            BaseAddress = gpioAddress,
            LogicalDeviceNumber = chip == Chip.IT8705F ? IT8705_GPIO_LDN : IT87XX_GPIO_LDN,
            RuntimeAddressRegister = chip == Chip.IT8705F ? BASE_ADDRESS_REGISTER : (byte)(BASE_ADDRESS_REGISTER + 2),
        });
    }

    private static uint CreateRawChipId(byte chipId, byte revision)
    {
        return ((uint)chipId << 24) | ((uint)revision << 16);
    }

    private static uint CreateRawChipId(ushort chipId, byte revision)
    {
        return ((uint)chipId << 16) | ((uint)revision << 8);
    }

    private IGigabyteController FindGigabyteEcUsingSmfi(LpcPort port)
    {
        const byte IT87_LD_ACTIVE_REGISTER = 0x30;
        const byte IT87XX_SMFI_LDN = 0x0F;

        port.Select(IT87XX_SMFI_LDN);

        // Check if the SMFI logical device is enabled
        byte enabled = port.ReadByte(IT87_LD_ACTIVE_REGISTER);
        Thread.Sleep(1);
        byte enabledVerify = port.ReadByte(IT87_LD_ACTIVE_REGISTER);

        // The EC has no SMFI or it's RAM access is not enabled, assume the controller is not present
        if (enabled != enabledVerify || enabled == 0)
            return null;

        IGigabyteIteController gigabyteIteController = HardwareDriver.Instance.CreateGigabyteIteController();

        if (gigabyteIteController != null)
        {
            return GigabyteController.TryCreate(gigabyteIteController, out GigabyteController controller)
                ? controller
                : null;
        }

        return IsaBridgeGigabyteController.TryCreate(out IsaBridgeGigabyteController fallbackController)
            ? fallbackController
            : null;
    }

    // ReSharper disable InconsistentNaming
    private const byte BASE_ADDRESS_REGISTER = 0x60;
    private const byte ALTERNATE_BASE_ADDRESS_REGISTER = 0x64;
    private const byte CHIP_ID_REGISTER = 0x20;
    private const byte CHIP_REVISION_REGISTER = 0x21;

    private const byte F71858_HARDWARE_MONITOR_LDN = 0x02;
    private const byte FINTEK_HARDWARE_MONITOR_LDN = 0x04;
    private const byte IT87_ENVIRONMENT_CONTROLLER_LDN = 0x04;
    private const byte IT8705_GPIO_LDN = 0x05;
    private const byte IT87XX_GPIO_LDN = 0x07;

    // Shared Memory/Flash Interface
    private const byte WINBOND_NUVOTON_HARDWARE_MONITOR_LDN = 0x0B;

    private const ushort FINTEK_VENDOR_ID = 0x1934;

    private const byte FINTEK_VENDOR_ID_REGISTER = 0x23;
    private const byte IT87_CHIP_VERSION_REGISTER = 0x22;

    private const ushort IT8883_BRIDGE_CHIP_ID = 0x8883;
    private const byte IT8883_BRIDGE_CONTROL_REGISTER = 0x22;
    private const byte IT8883_BRIDGE_TRANSPARENT = 0x80;

    private readonly ushort[] REGISTER_PORTS = { 0x2E, 0x4E };

    private readonly ushort[] VALUE_PORTS = { 0x2F, 0x4F };
    // ReSharper restore InconsistentNaming
}
