using Amazon.Lambda.Core;
using Microsoft.AspNetCore.Identity.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScanPay.DataModel.Model;
using ScanPay.Subscription.Model;
using ScanPay.SubscriptionService;
using ScanPay.Utility.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.RemoveSubscriptionAddOnItem
{
    public class Function : BaseLambdaClient
    {
        private const string OperationName = "RemoveSubscriptionAddOnItem::FunctionHandler";

        public async Task<object> FunctionHandler(JObject request, ILambdaContext context)
        {
            return await ProxyExecApiAsync<RemoveSubscriptionAddOnItemRequest, object>(
                context: context,
                operation: OperationName,
                request: request,
                action: async normalizedRequest =>
                {
                    await SubscriptionOperation.RemoveSubscriptionAddOnItemAsyncAsync(normalizedRequest.AccountID, normalizedRequest.ItemID, context);
                    return LambdaResponseFactory.Success<LambdaResponse>();
                },
                correlationID: GetCorrelationID(request, context),
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "RemoveSubscriptionAddOnItem",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                });
        }
    }
}
