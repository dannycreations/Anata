.PHONY: build test format

DOTNET_FLAGS = --artifacts-path .tmp -p:UseAppHost=false --nologo

build:
	dotnet build -c Release $(DOTNET_FLAGS)

test: build
	dotnet test -c Release $(DOTNET_FLAGS) --no-build

format:
	csharpier format .
