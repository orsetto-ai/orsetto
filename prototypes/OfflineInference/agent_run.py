"""Opt-in bounded agent proof using public inputs and the confined trained image."""

import sys

import trained_run


if __name__ == "__main__":
    sys.exit(trained_run.entrypoint(agent=True))
