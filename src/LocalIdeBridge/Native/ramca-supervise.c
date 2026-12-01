// Linux child lifetime bridge: no service, no periodic polling, no elevated privileges.
#define _GNU_SOURCE
#include <errno.h>
#include <poll.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <sys/signalfd.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <unistd.h>

int main(int argc, char **argv) {
    if (argc < 3) return 125;
    char *end;
    long host = strtol(argv[1], &end, 10);
    if (*end || host <= 1 || getppid() != host) return 125;
    int parent = (int)syscall(SYS_pidfd_open, (pid_t)host, 0);
    if (parent < 0 || getppid() != host) { perror("RAMCA pidfd"); return 125; }
    sigset_t signals, original;
    sigemptyset(&signals);
    sigaddset(&signals, SIGCHLD); sigaddset(&signals, SIGTERM);
    sigaddset(&signals, SIGINT); sigaddset(&signals, SIGHUP);
    if (sigprocmask(SIG_BLOCK, &signals, &original) < 0) return 125;
    int events = signalfd(-1, &signals, SFD_CLOEXEC);
    if (events < 0) return 125;
    pid_t child = fork();
    if (child < 0) return 125;
    if (child == 0) {
        if (setpgid(0, 0) < 0) _exit(125);
        close(parent); close(events);
        sigprocmask(SIG_SETMASK, &original, NULL);
        execvp(argv[2], &argv[2]);
        perror("RAMCA exec");
        _exit(errno == ENOENT ? 127 : 126);
    }
    // Both sides set the group, eliminating the fork/exec race before cancellation.
    if (setpgid(child, child) < 0 && errno != EACCES && errno != ESRCH) {
        kill(child, SIGKILL); waitpid(child, NULL, 0); return 125;
    }
    struct pollfd fds[] = {{parent, POLLIN, 0}, {events, POLLIN, 0}};
    int result = 125;
    for (;;) {
        siginfo_t info = {0};
        int done = waitid(P_PID, (id_t)child, &info, WEXITED | WNOHANG | WNOWAIT);
        if (done == 0 && info.si_pid == child) {
            result = info.si_code == CLD_EXITED ? info.si_status : 128 + info.si_status;
            break;
        }
        if (done < 0 && errno != EINTR) break;
        int ready = poll(fds, 2, -1);
        if (ready < 0) { if (errno == EINTR) continue; break; }
        if (fds[0].revents) { result = 143; break; }
        if (fds[1].revents & POLLIN) {
            struct signalfd_siginfo signal;
            if (read(events, &signal, sizeof(signal)) != sizeof(signal)) break;
            if (signal.ssi_signo != SIGCHLD) { result = 128 + (int)signal.ssi_signo; break; }
        }
    }
    // Also remove background children whose original command already exited.
    kill(-child, SIGKILL);
    while (waitpid(child, NULL, 0) < 0 && errno == EINTR) {}
    close(parent); close(events);
    return result;
}
