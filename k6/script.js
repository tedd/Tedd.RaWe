import http from 'k6/http';
import { check } from 'k6';

/*
export let options = {
    stages: [
        { duration: '10s', target: 500 }, // Ramp-up to 500 VUs
        { duration: '30s', target: 500 }, // Stay at 500 VUs for 30 seconds
        { duration: '10s', target: 0 },   // Ramp-down to 0 VUs
    ],
};
*/


export let options = {
    scenarios: {
        warmup: {
            executor: 'constant-arrival-rate',
            rate: 10000, // iterations/sec for warmup
            timeUnit: '1s',
            duration: '60s',
            preAllocatedVUs: 20000,
            gracefulStop: '0s',
            startTime: '0s',
        },
        load_test1: {
            executor: 'constant-arrival-rate',
            rate: 1000000, // iterations/sec
            timeUnit: '1s',
            duration: '10m',
            preAllocatedVUs: 20000,
            gracefulStop: '10s',
            startTime: '11s', // Starts after warmup
        },

    },
};

const targets = ['http://10.1.1.6:1081', 'http://10.1.1.7:1081'];

export default function () {
    const url = targets[__ITER % 2];
    let res = http.get(url);
    check(res, {
        'status is 200 or 503': (r) => r.status === 200 || r.status === 503,
    });
}
