OUT ?= mysql-pty-host
CFLAGS ?= -O2
WARN = -std=c11 -Wall -Wextra -Wpedantic -Wshadow -Wconversion -Wformat=2 -Werror
HARDEN = -D_FORTIFY_SOURCE=2 -fstack-protector-strong -fPIE -pie -Wl,-z,relro,-z,now

.PHONY: all
all:
	$(CC) $(CFLAGS) $(WARN) $(HARDEN) -s -o "$(OUT)" pty-host.c -lutil
