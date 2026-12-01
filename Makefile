ifeq ($(OS),Windows_NT)
SHELL = cmd.exe
DOTNET = "C:\Program Files\dotnet\dotnet.exe"
else
DOTNET = dotnet
endif

.PHONY: run build test check smoke linux-daemon deb

ifeq ($(OS),Windows_NT)
run:
	dev-run.cmd
else
run: linux-daemon
endif

build:
	$(DOTNET) build ClaudeUsageWidget.sln

test:
	$(DOTNET) test tests/ClaudeUsageWidget.Tests/ClaudeUsageWidget.Tests.csproj

check:
	$(DOTNET) test ClaudeUsageWidget.sln

smoke:
	./scripts/smoke-daemon.sh

linux-daemon:
	$(DOTNET) run --project src/ClaudeUsageWidget.LinuxDaemon/ClaudeUsageWidget.LinuxDaemon.csproj

deb:
	./scripts/build-deb.sh
