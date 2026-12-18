using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace V380NVRRecorder.src
{
    public class StatusResponse
    {
        public string status { get; set; } = default!;
        public DateTime timestamp { get; set; }
    }
}