# Host-side protocol tests (Linux/macOS, no Switch needed):
#   make -C tests
# Builds the portable MTP responder against an emulated USB bulk pipe with
# ASan/UBSan, then runs the Python MTP initiator at USB 2 and USB 3 packet sizes.
CC      ?= cc
CFLAGS  := -std=gnu11 -O1 -g -Wall -Wextra -Wno-unused-parameter -fsanitize=address,undefined -I../source
SRCS    := ../source/mtp.c ../source/objdb.c ../source/dataset.c ../source/shared_file.c ../source/status.c host_transport.c host_main.c
NETSRCS := ../source/net_server.c ../source/ringio.c ../source/shared_file.c ../source/status.c host_net.c

all: test

build/host_mtp: $(SRCS) $(wildcard ../source/*.h)
	@mkdir -p build
	$(CC) $(CFLAGS) -o $@ $(SRCS) -lpthread

build/host_net: $(NETSRCS) $(wildcard ../source/*.h)
	@mkdir -p build
	$(CC) $(CFLAGS) -o $@ $(NETSRCS) -lpthread

test: build/host_mtp build/host_net
	python3 mtp_test.py build/host_mtp 512
	python3 mtp_test.py build/host_mtp 1024
	python3 net_test.py build/host_net

clean:
	rm -rf build

.PHONY: all test clean
