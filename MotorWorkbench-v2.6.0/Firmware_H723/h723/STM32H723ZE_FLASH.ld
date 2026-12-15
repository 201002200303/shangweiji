ENTRY(Reset_Handler)
MEMORY
{
  FLASH (rx)  : ORIGIN = 0x08000000, LENGTH = DEFINED(__mwb_app_sector0_only) ? 128K : 512K
  DTCM (xrw)  : ORIGIN = 0x20000000, LENGTH = 128K
}
_estack = ORIGIN(DTCM) + LENGTH(DTCM);
PROVIDE(__mwb_profile_start = 0x08038000);
PROVIDE(__mwb_profile_end = 0x08040000);
PROVIDE(__mwb_recipe_start = 0x08040000);
PROVIDE(__mwb_recipe_end = 0x08080000);
PHDRS
{
  flash PT_LOAD FLAGS(5);
  dtcm PT_LOAD FLAGS(6);
}
SECTIONS
{
  .isr_vector : { . = ALIGN(4); KEEP(*(.isr_vector)); } > FLASH :flash
  .text : { *(.text*) *(.rodata*) KEEP(*(.init)) KEEP(*(.fini)) . = ALIGN(4); } > FLASH :flash
  .ARM.extab : { *(.ARM.extab*) } > FLASH :flash
  .ARM.exidx : { __exidx_start = .; *(.ARM.exidx*); __exidx_end = .; } > FLASH :flash
  .preinit_array : {
    PROVIDE_HIDDEN(__preinit_array_start = .); KEEP(*(.preinit_array*));
    PROVIDE_HIDDEN(__preinit_array_end = .);
  } > FLASH :flash
  .init_array : {
    PROVIDE_HIDDEN(__init_array_start = .); KEEP(*(SORT(.init_array.*))) KEEP(*(.init_array*));
    PROVIDE_HIDDEN(__init_array_end = .);
  } > FLASH :flash
  .fini_array : {
    PROVIDE_HIDDEN(__fini_array_start = .); KEEP(*(SORT(.fini_array.*))) KEEP(*(.fini_array*));
    PROVIDE_HIDDEN(__fini_array_end = .);
  } > FLASH :flash
  .data : {
    . = ALIGN(4); _sdata = .; *(.data*) . = ALIGN(4); _edata = .;
  } > DTCM AT > FLASH :dtcm
  _sidata = LOADADDR(.data);
  .bss (NOLOAD) : {
    . = ALIGN(4); _sbss = .; *(.bss*) *(COMMON) . = ALIGN(4); _ebss = .;
  } > DTCM :dtcm
  . = ALIGN(8);
  PROVIDE(end = .);
  PROVIDE(_end = .);
  ASSERT(_estack - _ebss >= 4096, "DTCM stack under 4 KiB")
}
