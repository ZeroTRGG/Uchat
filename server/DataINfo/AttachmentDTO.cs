using System;
using Microsoft.EntityFrameworkCore.Metadata.Internal;

namespace server.Datainfo;


public class AttachmentDto
{
    public int Id { get; set; }

    public int message_id { get; set; }
    public string? file_name { get; set; }

    public long file_size { get; set; }

    public string mime_type { get; set; }

    public string file_hash { get; set; }

}