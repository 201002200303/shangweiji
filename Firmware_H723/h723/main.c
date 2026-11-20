#include "h723.h"

int main(void)
{
    uint32_t boot = h723_init();
    h723_runtime(boot);
    h723_fatal();
    return 1;
}
