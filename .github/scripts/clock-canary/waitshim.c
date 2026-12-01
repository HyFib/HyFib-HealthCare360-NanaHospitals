// The clock canary's wait shim (docs/testing/CLOCK-CANARY.md), loaded before libfaketime:
//   LD_PRELOAD="waitshim.so /usr/lib/x86_64-linux-gnu/faketime/libfaketimeMT.so.1"
//
// libfaketime 0.9.10 runs the blocking waits it wraps (epoll_wait, poll, select, nanosleep and the like) with faking
// switched off for the thread. A signal handler that reads the clock during such a wait reads the real time. PostgreSQL's
// SIGALRM handler does, for lock_timeout and statement_timeout: it finds its deadline, set in the faked time, still the
// clock's offset away and sets the alarm again instead of firing, so a lock wait never times out and tests that rely on
// one hang. Here the waits that take a relative timeout go straight to the kernel; with an offset only (no rate), that is
// all libfaketime's wrappers did besides. Waits until an absolute time (pthread_cond_timedwait, sem_timedwait,
// timer_settime, timerfd_settime, an absolute clock_nanosleep on a faked clock) stay libfaketime's: it turns a faked
// deadline into a real one.
//
// Build: gcc -O2 -shared -fPIC -Wall -Wextra -o waitshim.so waitshim.c -ldl
#define _GNU_SOURCE
#include <dlfcn.h>
#include <errno.h>
#include <poll.h>
#include <signal.h>
#include <stddef.h>
#include <sys/epoll.h>
#include <sys/select.h>
#include <sys/syscall.h>
#include <time.h>
#include <unistd.h>

// The kernel's sigset is 8 bytes on x86-64, not glibc's 128.
#define KERNEL_SIGSET_SIZE ((size_t)8)

int epoll_wait(int epfd, struct epoll_event *events, int maxevents, int timeout) {
    return (int)syscall(SYS_epoll_pwait, epfd, events, maxevents, timeout, NULL, KERNEL_SIGSET_SIZE);
}

int epoll_pwait(int epfd, struct epoll_event *events, int maxevents, int timeout, const sigset_t *sigmask) {
    return (int)syscall(SYS_epoll_pwait, epfd, events, maxevents, timeout, sigmask, KERNEL_SIGSET_SIZE);
}

int poll(struct pollfd *fds, nfds_t nfds, int timeout) {
    struct timespec ts, *tp = NULL;
    if (timeout >= 0) {
        ts.tv_sec = timeout / 1000;
        ts.tv_nsec = (long)(timeout % 1000) * 1000000L;
        tp = &ts;
    }
    return (int)syscall(SYS_ppoll, fds, nfds, tp, NULL, KERNEL_SIGSET_SIZE);
}

int ppoll(struct pollfd *fds, nfds_t nfds, const struct timespec *tmo, const sigset_t *sigmask) {
    struct timespec ts, *tp = NULL;
    if (tmo) {
        ts = *tmo; // the kernel writes back the time left; the caller's copy is const
        tp = &ts;
    }
    return (int)syscall(SYS_ppoll, fds, nfds, tp, sigmask, KERNEL_SIGSET_SIZE);
}

int select(int nfds, fd_set *readfds, fd_set *writefds, fd_set *exceptfds, struct timeval *timeout) {
    return (int)syscall(SYS_select, nfds, readfds, writefds, exceptfds, timeout);
}

int pselect(int nfds, fd_set *readfds, fd_set *writefds, fd_set *exceptfds, const struct timespec *tmo, const sigset_t *sigmask) {
    struct timespec ts, *tp = NULL;
    struct {
        const sigset_t *set;
        size_t size;
    } mask = {sigmask, KERNEL_SIGSET_SIZE};
    if (tmo) {
        ts = *tmo;
        tp = &ts;
    }
    return (int)syscall(SYS_pselect6, nfds, readfds, writefds, exceptfds, tp, sigmask ? &mask : NULL);
}

int nanosleep(const struct timespec *req, struct timespec *rem) {
    return (int)syscall(SYS_nanosleep, req, rem);
}

int usleep(useconds_t usec) {
    struct timespec ts = {usec / 1000000, (long)(usec % 1000000) * 1000L};
    return (int)syscall(SYS_nanosleep, &ts, NULL);
}

unsigned int sleep(unsigned int seconds) {
    struct timespec ts = {seconds, 0}, rem = {0, 0};
    if (syscall(SYS_nanosleep, &ts, &rem) == 0) {
        return 0;
    }
    return (unsigned int)rem.tv_sec + (rem.tv_nsec > 0);
}

int clock_nanosleep(clockid_t clock, int flags, const struct timespec *req, struct timespec *rem) {
    // An absolute sleep on a clock libfaketime fakes names a faked instant: libfaketime turns it into a real one.
    if ((flags & TIMER_ABSTIME) && clock != CLOCK_MONOTONIC && clock != CLOCK_MONOTONIC_RAW && clock != CLOCK_BOOTTIME) {
        static int (*next)(clockid_t, int, const struct timespec *, struct timespec *);
        if (!next) {
            next = (int (*)(clockid_t, int, const struct timespec *, struct timespec *))dlsym(RTLD_NEXT, "clock_nanosleep");
        }
        return next(clock, flags, req, rem);
    }
    long result = syscall(SYS_clock_nanosleep, clock, flags, req, rem);
    return result == -1 ? errno : 0;
}
